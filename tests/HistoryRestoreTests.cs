using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using ViModManager.Core;
using ViModManager.Models;
using Xunit;

namespace ViModManager.Tests;

/// <summary>
/// History entries record the deployment they changed, so an unload or a version replacement can be
/// undone from the History page. Replaced archives are kept aside until the log is cleared.
/// </summary>
public sealed class HistoryRestoreTests : IDisposable
{
    private readonly string _root;

    public HistoryRestoreTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "vimm-restore-" + Guid.NewGuid().ToString("N"));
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
            // Best-effort cleanup for a temp directory.
        }
    }

    [Fact]
    public void AnUnloadCanBeRestored()
    {
        ModManager manager = NewManager();
        string target = Target();
        var (mod, _) = manager.ImportPackage(Package("v1", "first"));
        manager.Install(mod, target);
        manager.Uninstall(mod, target);

        HistoryEntry entry = manager.History.Current.Entries.Single(item => item.Action == "Unloaded");
        Assert.True(entry.CanRestore);

        manager.RestoreHistory(entry, target);

        Assert.True(mod.Installed);
        Assert.Equal("first", File.ReadAllText(Path.Combine(target, "a.txt")));
        Assert.Equal("Restored", manager.History.Current.Entries[0].Action);
    }

    [Fact]
    public void AReplacementCanBeRestoredAfterTheOldRecordIsGone()
    {
        ModManager manager = NewManager();
        string target = Target();
        var (first, _) = manager.ImportPackage(Package("v1", "first"));
        manager.Install(first, target);
        string firstHash = first.Sha256;

        ModRecord second = manager.ReplacePackage(first, Package("v2", "second"), target);
        HistoryEntry entry = manager.History.Current.Entries.Single(item => item.Action == "Updated");
        Assert.True(entry.CanRestore);
        Assert.True(Directory.GetFiles(manager.HistoryDir).Length == 1);

        manager.RestoreHistory(entry, target);

        Assert.Equal("first", File.ReadAllText(Path.Combine(target, "a.txt")));
        ModRecord restored = Assert.Single(manager.ListMods());
        Assert.Equal(firstHash, restored.Sha256);
        Assert.True(restored.Installed);
        Assert.NotEqual(second.Sha256, restored.Sha256);
    }

    [Fact]
    public void KeptArchivesAreCappedOldestFirstWithoutLosingTheEntry()
    {
        ModManager manager = NewManager();
        string target = Target();
        var (first, _) = manager.ImportPackage(Package("v1", "first"));
        manager.Install(first, target);
        manager.HistoryArchiveCapBytes = 1;

        ModRecord second = manager.ReplacePackage(first, Package("v2", "second"), target);

        int kept = Directory.Exists(manager.HistoryDir)
            ? Directory.GetFiles(manager.HistoryDir).Length
            : 0;
        Assert.Equal(0, kept);
        HistoryEntry entry = manager.History.Current.Entries.Single(item => item.Action == "Updated");
        Assert.Null(entry.PreviousArchive);
        Assert.True(entry.PreviousInstalled);
        Assert.True(second.Installed);
    }

    [Fact]
    public void ClearingTheLogDropsTheArchivesKeptForRestore()
    {
        ModManager manager = NewManager();
        string target = Target();
        var (first, _) = manager.ImportPackage(Package("v1", "first"));
        manager.Install(first, target);
        manager.ReplacePackage(first, Package("v2", "second"), target);
        Assert.NotEmpty(Directory.GetFiles(manager.HistoryDir));

        manager.ClearHistory();

        Assert.Empty(manager.History.Current.Entries);
        Assert.False(Directory.Exists(manager.HistoryDir));
    }

    private string Target()
    {
        string target = Path.Combine(_root, "target-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(target);
        return target;
    }

    private ModManager NewManager()
    {
        string data = Path.Combine(_root, "data-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(data);
        return new ModManager(
            new JsonStore<ModDatabase>(Path.Combine(data, "mods.json")),
            new JsonStore<HistoryDatabase>(Path.Combine(data, "history.json")),
            Path.Combine(_root, "mods"),
            Path.Combine(_root, "backups"));
    }

    private string Package(string stem, string payload)
    {
        string manifest = """
        {
          "id": "restore-me",
          "name": "Restore Me",
          "version": "1.0.0",
          "files": [ { "source": "a.txt", "destination": "a.txt" } ]
        }
        """;

        string path = Path.Combine(_root, stem + ".zip");
        using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
        using (var writer = new StreamWriter(
                   archive.CreateEntry(Packages.ManifestFileName).Open(), new UTF8Encoding(false)))
        {
            writer.Write(manifest);
        }

        using (var writer = new StreamWriter(
                   archive.CreateEntry("a.txt").Open(), new UTF8Encoding(false)))
        {
            writer.Write(payload);
        }

        return path;
    }
}
