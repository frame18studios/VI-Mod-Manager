using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using ViModManager.Core;
using ViModManager.Models;
using Xunit;

namespace ViModManager.Tests;

/// <summary>Offline coverage for turning missing modpack entries into a confirmed download queue.</summary>
public sealed class ModpackQueueTests : IDisposable
{
    private readonly string _root;
    private static readonly string ValidHash = new('a', 64);

    public ModpackQueueTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "vimm-queue-" + Guid.NewGuid().ToString("N"));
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
            // Best-effort temp cleanup.
        }
    }

    [Fact]
    public void PlannerQueuesOnlySavedHttpsLinksAndKeepsTheOrder()
    {
        var entries = new[]
        {
            Entry("First", "1.0", "https://example.com/files/first.zip", ValidHash, 4096),
            Entry("No link", "2.0", "", ""),
            Entry("Insecure", "3.0", "http://example.com/files/insecure.zip", ""),
            Entry("Unhashed", "4.0", "https://example.com/files/unhashed.zip", "abc123"),
        };

        ModpackQueuePlan plan = ModpackQueue.Plan(entries);

        Assert.Equal(new[] { "First 1.0", "Unhashed 4.0" }, plan.Items.Select(item => item.Label));
        Assert.Equal("https://example.com/files/first.zip", plan.Items[0].Url);
        Assert.Equal(ValidHash, plan.Items[0].Sha256);
        Assert.Equal(4096, plan.Items[0].Length);
        Assert.Equal("", plan.Items[1].Sha256);
        Assert.Equal(new[] { "No link 2.0", "Insecure 3.0" }, plan.WithoutLinks);
        string warning = Assert.Single(plan.Warnings);
        Assert.Contains("malformed", warning, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void PlannerDeduplicatesLinksAndKeepsTheFirstSavedHash()
    {
        string firstHash = new('b', 64);
        string secondHash = new('c', 64);
        var entries = new[]
        {
            Entry("First", "1.0", "https://example.com/files/shared.zip", firstHash),
            Entry("Repeated", "1.0", "https://example.com/files/shared.zip", secondHash),
            Entry("Third", "2.0", "https://example.com/files/shared.zip", ""),
        };

        ModpackQueuePlan plan = ModpackQueue.Plan(entries);

        ModpackQueueItem item = Assert.Single(plan.Items);
        Assert.Equal("First 1.0", item.Label);
        Assert.Equal(firstHash, item.Sha256);
        string warning = Assert.Single(plan.Warnings);
        Assert.Contains("different hashes", warning, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void PlannerUsesTheFirstAvailableSavedHashForADuplicateLink()
    {
        var entries = new[]
        {
            Entry("First", "1.0", "https://example.com/files/shared.zip", ""),
            Entry("Second", "1.0", "https://example.com/files/shared.zip", ValidHash),
        };

        ModpackQueuePlan plan = ModpackQueue.Plan(entries);

        ModpackQueueItem item = Assert.Single(plan.Items);
        Assert.Equal("First 1.0", item.Label);
        Assert.Equal(ValidHash, item.Sha256);
        Assert.Empty(plan.Warnings);
    }

    [Fact]
    public void CancelledConfirmationReturnsNoQueueWork()
    {
        ModpackQueuePlan plan = ModpackQueue.Plan(new[]
        {
            Entry("Pending", "1.0", "https://example.com/files/pending.zip", ValidHash),
        });

        Assert.Single(plan.Items);
        Assert.Empty(plan.AfterConfirmation(false));
        Assert.Equal(plan.Items, plan.AfterConfirmation(true));
    }

    [Fact]
    public void ApplyModpackSeparatesMatchedFromMissingAndQueuesOnlyTheMissingLink()
    {
        ModManager manager = NewManager();
        manager.ImportPackage(Package("installed", """
        {
          "id": "installed",
          "name": "Installed",
          "files": [ { "source": "a.txt", "destination": "a.txt" } ]
        }
        """, ("a.txt", "payload")));

        ModpackDocument document = manager.BuildModpack("Mixed", null);
        document.Entries.Add(new ModpackEntry
        {
            Id = "missing",
            Name = "Missing",
            Version = "1.0",
            Package = "missing.zip",
            Sha256 = ValidHash,
            SourceUrl = "https://example.com/files/missing.zip",
            SourceLength = 123,
            Enabled = true,
            Priority = 1,
        });
        document.Entries.Add(new ModpackEntry
        {
            Name = "Manual",
            Version = "2.0",
            Enabled = true,
            Priority = 2,
        });

        string path = Path.Combine(_root, "mixed.vmmpack");
        ModpackBundles.Write(path, document);
        ModpackDocument loaded = ModpackBundles.Read(path);

        ModpackApplyResult result = manager.ApplyModpack(loaded);

        Assert.Equal(1, result.Applied);
        Assert.Equal(2, result.Missing.Count);

        ModpackQueuePlan plan = ModpackQueue.Plan(result.Missing);
        ModpackQueueItem item = Assert.Single(plan.Items);
        Assert.Equal("Missing 1.0", item.Label);
        Assert.Equal("https://example.com/files/missing.zip", item.Url);
        Assert.Equal(ValidHash, item.Sha256);
        Assert.Equal(123, item.Length);
        Assert.Equal("Manual 2.0", Assert.Single(plan.WithoutLinks));
        Assert.Empty(plan.AfterConfirmation(false));
        Assert.Single(plan.AfterConfirmation(true));
    }

    [Fact]
    public void CorruptedModpackFilesAreRejectedWithoutLeavingQueueState()
    {
        string truncated = Path.Combine(_root, "truncated.vmmpack");
        File.WriteAllText(truncated, "{\"Version\":1,\"Name\":\"Half\",\"Entries\":[{\"Id\":\"a\"");

        string malformed = Path.Combine(_root, "malformed.vmmpack");
        File.WriteAllText(malformed, "not a modpack");

        foreach (string path in new[] { truncated, malformed })
        {
            Assert.Throws<PackageException>(() => ModpackBundles.Read(path));
        }

        // A readable document without an entry list plans no work at all.
        string empty = Path.Combine(_root, "empty.vmmpack");
        File.WriteAllText(empty, "{\"Version\":1,\"Name\":\"Empty\",\"Entries\":null}");
        ModpackDocument document = ModpackBundles.Read(empty);
        Assert.Empty(document.Entries);
        Assert.Empty(ModpackQueue.Plan(document.Entries).Items);

        // Reading or planning never stages a temporary file beside the modpack.
        Assert.Empty(Directory.GetFiles(_root, "*.tmp"));
        Assert.Empty(Directory.GetFiles(_root, ".*.tmp"));
    }

    private static ModpackEntry Entry(
        string name,
        string version,
        string url,
        string hash,
        long? length = null) => new()
        {
            Name = name,
            Version = version,
            SourceUrl = url,
            Sha256 = hash,
            SourceLength = length,
            Enabled = true,
        };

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

    private string Package(string stem, string manifest, params (string Name, string Body)[] files)
    {
        string path = Path.Combine(_root, stem + ".zip");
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
