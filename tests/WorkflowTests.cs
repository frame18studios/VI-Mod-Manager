using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using ViModManager.Core;
using ViModManager.Models;
using Xunit;

namespace ViModManager.Tests;

/// <summary>End-to-end checks for the offline collection, ledger, saved target and conflict flows.</summary>
public sealed class WorkflowTests : IDisposable
{
    private readonly string _root;

    public WorkflowTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "vimm-workflow-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_root))
            {
                Directory.Delete(_root, true);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // best-effort cleanup
        }
    }

    [Fact]
    public void OfflineCollectionImportsVerifiedPackagesAndAppliesMetadata()
    {
        string downloads = Path.Combine(_root, "downloads");
        Directory.CreateDirectory(downloads);
        string alpha = Package(downloads, "alpha", """
        {
          "id": "alpha",
          "name": "Alpha",
          "files": [ { "source": "alpha.txt", "destination": "alpha.txt" } ]
        }
        """, ("alpha.txt", "A"));
        string beta = Package(downloads, "beta", """
        {
          "id": "beta",
          "name": "Beta",
          "files": [ { "source": "beta.txt", "destination": "beta.txt" } ]
        }
        """, ("beta.txt", "B"));

        var document = new ModpackDocument
        {
            Version = ModpackBundles.CurrentVersion,
            Name = "Offline",
            Entries =
            {
                Entry("alpha", "Alpha", alpha, enabled: false, priority: 0),
                Entry("beta", "Beta", beta, enabled: true, priority: 1),
            },
        };

        ModManager manager = NewManager();
        CollectionInstallResult result = CollectionResolver.Install(manager, document, downloads);

        Assert.Equal(2, result.Imported);
        Assert.Equal(2, result.Applied);
        Assert.Empty(result.Missing);
        var mods = manager.ListMods();
        Assert.Equal(2, mods.Count);
        Assert.False(mods.Single(mod => mod.Name == "Alpha").Enabled);
        Assert.True(mods.Single(mod => mod.Name == "Beta").Enabled);
        Assert.Equal(0, mods.Single(mod => mod.Name == "Alpha").Priority);

        CollectionInstallResult again = CollectionResolver.Install(manager, document, downloads);
        Assert.Equal(0, again.Imported);
        Assert.Equal(2, again.Applied);
        Assert.Equal(2, manager.ListMods().Count);
    }

    [Fact]
    public void StorageLedgerReportsArchiveAndDeployedBytes()
    {
        ModManager manager = NewManager();
        var (mod, _) = manager.ImportPackage(Package(_root, "ledger", """
        {
          "id": "ledger",
          "name": "Ledger",
          "files": [ { "source": "data.bin", "destination": "data.bin" } ]
        }
        """, ("data.bin", new string('x', 4096))));

        string target = Path.Combine(_root, "target");
        Directory.CreateDirectory(target);
        manager.Install(mod, target);

        ModStorageUsage usage = Assert.Single(manager.MeasureModStorage());
        Assert.True(usage.ArchiveBytes > 0);
        Assert.True(usage.DeployedBytes > 0);
        Assert.Equal(usage.ArchiveBytes + usage.DeployedBytes + usage.BackupBytes, usage.TotalBytes);
    }

    [Fact]
    public void SourceLinkAcceptsOnlyHttpsAndCanBeCleared()
    {
        ModManager manager = NewManager();
        var (mod, _) = manager.ImportPackage(Package(_root, "source-link", """
        {
          "id": "source-link",
          "name": "Source Link",
          "files": [ { "source": "a.txt", "destination": "a.txt" } ]
        }
        """, ("a.txt", "A")));

        Assert.Throws<InvalidOperationException>(() => manager.SetSourceUrl(mod, "http://example.com/mod.zip"));
        Assert.Throws<InvalidOperationException>(() => manager.SetSourceUrl(mod, "not a url"));
        Assert.Equal("", mod.SourceUrl);

        manager.SetSourceUrl(mod, "https://example.com/mod.zip");
        Assert.Equal("https://example.com/mod.zip", mod.SourceUrl);
        Assert.Equal("https://example.com/mod.zip", manager.Get(mod.Id)!.SourceUrl);

        manager.SetSourceUrl(mod, "");
        Assert.Equal("", mod.SourceUrl);
    }

    [Fact]
    public void SavedTargetsAreDeduplicatedCappedAndForgettable()
    {
        var settings = new AppSettings();
        for (int index = 0; index < 14; index++)
        {
            settings.RememberTarget($"C:/games/target-{index}");
        }

        Assert.Equal(12, settings.SavedTargets.Count);
        Assert.Equal("C:/games/target-13", settings.SavedTargets[0]);
        Assert.DoesNotContain("C:/games/target-0", settings.SavedTargets);

        settings.RememberTarget("c:/games/TARGET-13");
        Assert.Equal(12, settings.SavedTargets.Count);
        Assert.Equal("c:/games/TARGET-13", settings.SavedTargets[0]);

        settings.ForgetTarget("c:/games/target-13");
        Assert.Equal(11, settings.SavedTargets.Count);

        string path = Path.Combine(_root, "settings.json");
        var store = new JsonStore<AppSettings>(path);
        store.Current.RememberTarget("C:/games/persisted");
        store.Save();

        var reloaded = new JsonStore<AppSettings>(path);
        reloaded.Current.Normalize();
        Assert.Equal("C:/games/persisted", reloaded.Current.SavedTargets[0]);
    }

    [Fact]
    public void PatchOnlyClashesAreExplainedWithTheirKeys()
    {
        ModManager manager = NewManager();
        manager.ImportPackage(Package(_root, "first-patch", """
        {
          "id": "first-patch",
          "name": "First Patch",
          "files": [ { "source": "readme.txt", "destination": "docs/readme.txt" } ],
          "patches": [
            { "file": "settings.ini", "set": { "Graphics.Quality": "2", "Audio.Volume": "5" } }
          ]
        }
        """, ("readme.txt", "first")));
        manager.ImportPackage(Package(_root, "second-patch", """
        {
          "id": "second-patch",
          "name": "Second Patch",
          "files": [ { "source": "readme.txt", "destination": "docs/readme.txt" } ],
          "patches": [
            { "file": "settings.ini", "set": { "Graphics.Quality": "3" } }
          ]
        }
        """, ("readme.txt", "second")));

        PatchConflictNode node = Assert.Single(manager.PatchConflicts());
        Assert.Equal("settings.ini", node.Destination);
        Assert.Equal(2, node.Claimants.Count);

        ConflictExplanation explanation = ConflictExplainer.ExplainPatch(node, manager);
        string conflict = Assert.Single(explanation.KeyConflicts);
        Assert.Contains("Graphics.Quality", conflict);
        Assert.Contains("First Patch=2", conflict);
        Assert.Contains("Second Patch=3", conflict);
    }

    private ModManager NewManager()
    {
        string data = Path.Combine(_root, "data");
        Directory.CreateDirectory(data);
        return new ModManager(
            new JsonStore<ModDatabase>(Path.Combine(data, "mods.json")),
            new JsonStore<HistoryDatabase>(Path.Combine(data, "history.json")),
            Path.Combine(_root, "mods"),
            Path.Combine(_root, "backups"));
    }

    private static ModpackEntry Entry(string id, string name, string path, bool enabled, int priority) => new()
    {
        Id = id,
        Name = name,
        Package = Path.GetFileName(path),
        Sha256 = Hashing.Sha256File(path),
        Size = new FileInfo(path).Length,
        Enabled = enabled,
        Priority = priority,
        Kind = "Other",
    };

    private static string Package(
        string folder,
        string stem,
        string manifest,
        params (string Name, string Body)[] files)
    {
        string path = Path.Combine(folder, stem + ".zip");
        using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
        using (var writer = new StreamWriter(archive.CreateEntry(Packages.ManifestFileName).Open()))
        {
            writer.Write(manifest);
        }

        foreach (var (name, body) in files)
        {
            using var writer = new StreamWriter(archive.CreateEntry(name).Open());
            writer.Write(body);
        }

        return path;
    }
}
