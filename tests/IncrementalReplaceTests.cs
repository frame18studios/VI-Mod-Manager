using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using ViModManager.Core;
using ViModManager.Models;
using Xunit;

namespace ViModManager.Tests;

/// <summary>
/// Replacing a deployed package only rewrites payloads whose bytes changed: unchanged files keep
/// their deployed bytes and the original pre-deployment backups, and files the new version drops
/// are restored or removed.
/// </summary>
public sealed class IncrementalReplaceTests : IDisposable
{
    private readonly string _root;

    public IncrementalReplaceTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "vimm-update-" + Guid.NewGuid().ToString("N"));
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
    public void UnchangedFilesKeepTheirBytesAndTheOriginalBackup()
    {
        ModManager manager = NewManager();
        string target = Target();
        File.WriteAllText(Path.Combine(target, "a.txt"), "original-a");
        File.WriteAllText(Path.Combine(target, "b.txt"), "original-b");
        var (first, _) = manager.ImportPackage(Package("v1", ("a.txt", "same"), ("b.txt", "old")));
        manager.Install(first, target);

        string unchanged = Path.Combine(target, "a.txt");
        DateTime stamp = new(2001, 2, 3, 4, 5, 6, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(unchanged, stamp);

        ModRecord second = manager.ReplacePackage(first, Package("v2", ("a.txt", "same"), ("b.txt", "new")), target);

        Assert.Equal(stamp, File.GetLastWriteTimeUtc(unchanged));
        Assert.Equal("same", File.ReadAllText(unchanged));
        Assert.Equal("new", File.ReadAllText(Path.Combine(target, "b.txt")));
        InstalledFile carried = second.InstalledFiles.Single(file => file.Destination == "a.txt");
        Assert.NotNull(carried.Backup);

        manager.Uninstall(second, target);
        Assert.Equal("original-a", File.ReadAllText(unchanged));
        Assert.Equal("original-b", File.ReadAllText(Path.Combine(target, "b.txt")));
    }

    [Fact]
    public void AReplacementPlanKeepsUnchangedPayloadsAndCountsOnlyNewBytes()
    {
        ModManager manager = NewManager();
        string target = Target();
        var (first, _) = manager.ImportPackage(Package("v1", ("a.txt", "same"), ("b.txt", "old")));
        manager.Install(first, target);
        var (second, _) = manager.ImportPackage(Package("v2", ("a.txt", "same"), ("b.txt", "new")));

        DeploymentPlan plan = manager.BuildPlan(second, target, first.Id, first);

        Assert.True(plan.CanDeploy);
        DeploymentPlanEntry kept = Assert.Single(plan.Entries, entry => entry.Destination == "a.txt");
        Assert.Equal("keep", kept.Action);
        Assert.Equal(0, kept.BytesToWrite);
        Assert.NotNull(kept.ReusePrevious);
        DeploymentPlanEntry changed = Assert.Single(plan.Entries, entry => entry.Destination == "b.txt");
        Assert.Equal("replace", changed.Action);
        Assert.Equal(Encoding.UTF8.GetByteCount("new"), plan.BytesToWrite);
        Assert.Equal(0, plan.BytesToBackup);
    }

    [Fact]
    public void ABlockedReplacementLeavesTheCurrentDeploymentUntouched()
    {
        ModManager manager = NewManager();
        string target = Target();
        var (first, _) = manager.ImportPackage(Package("v1", ("a.txt", "first")));
        manager.Install(first, target);
        manager.FreeSpaceProbe = _ => 1024;

        Assert.Throws<PackageException>(() =>
            manager.ReplacePackage(first, Package("v2", ("a.txt", "second")), target));

        Assert.True(first.Installed);
        Assert.Equal("first", File.ReadAllText(Path.Combine(target, "a.txt")));
        ModRecord remaining = Assert.Single(manager.ListMods());
        Assert.Equal(first.Sha256, remaining.Sha256);
    }

    [Fact]
    public void FilesTheNewVersionDropsAreRestoredToTheirOriginals()
    {
        ModManager manager = NewManager();
        string target = Target();
        File.WriteAllText(Path.Combine(target, "dropped.txt"), "original-dropped");
        var (first, _) = manager.ImportPackage(
            Package("v1", ("kept.txt", "kept"), ("dropped.txt", "temporary")));
        manager.Install(first, target);

        ModRecord second = manager.ReplacePackage(first, Package("v2", ("kept.txt", "kept")), target);

        Assert.Equal("kept", File.ReadAllText(Path.Combine(target, "kept.txt")));
        Assert.Equal("original-dropped", File.ReadAllText(Path.Combine(target, "dropped.txt")));
        Assert.DoesNotContain(second.InstalledFiles, file => file.Destination == "dropped.txt");
    }

    [Fact]
    public void NewFilesAreAddedAndOnlyTheyAreWritten()
    {
        ModManager manager = NewManager();
        string target = Target();
        var (first, _) = manager.ImportPackage(Package("v1", ("kept.txt", "kept")));
        manager.Install(first, target);
        string kept = Path.Combine(target, "kept.txt");
        DateTime stamp = new(2002, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(kept, stamp);

        ModRecord second = manager.ReplacePackage(
            first,
            Package("v2", ("kept.txt", "kept"), ("added.txt", "added")),
            target);

        Assert.Equal(stamp, File.GetLastWriteTimeUtc(kept));
        Assert.Equal("added", File.ReadAllText(Path.Combine(target, "added.txt")));
        Assert.Equal(2, second.InstalledFiles.Count);
    }

    [Fact]
    public void AReplacementArchiveTransfersOnlyChangedBlocks()
    {
        ModManager manager = NewManager();
        string target = Target();
        // Keep every byte in the two-byte UTF-8 range so a same-length edit keeps block offsets.
        var random = new Random(9);
        byte[] original = new byte[512 * 1024];
        for (int index = 0; index < original.Length; index++)
        {
            original[index] = (byte)(128 + random.Next(128));
        }

        byte[] updated = original.ToArray();
        for (int index = 150_000; index < 154_096; index++)
        {
            updated[index] = (byte)(128 + random.Next(128));
        }

        string stale = Encoding.Latin1.GetString(original);
        string current = Encoding.Latin1.GetString(updated);
        var (first, _) = manager.ImportPackage(
            Package("large-v1", CompressionLevel.NoCompression, ("payload.bin", stale)));
        manager.Install(first, target);

        ModRecord second = manager.ReplacePackage(
            first,
            Package("large-v2", CompressionLevel.NoCompression, ("payload.bin", current)),
            target);

        PackageTransferResult? transfer = manager.LastPackageTransfer;
        Assert.NotNull(transfer);
        Assert.True(transfer!.UsedDelta, transfer.Fallback);
        Assert.True(transfer.BytesTransferred < transfer.FullBytes);
        string stored = Path.Combine(manager.ModsDir, second.Package);
        Assert.Equal(second.Sha256, Hashing.Sha256File(stored));
        Assert.Equal(
            Encoding.UTF8.GetBytes(current),
            File.ReadAllBytes(Path.Combine(target, "payload.bin")));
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

    private string Package(string stem, params (string Name, string Body)[] files) =>
        Package(stem, CompressionLevel.Optimal, files);

    private string Package(
        string stem,
        CompressionLevel level,
        params (string Name, string Body)[] files)
    {
        string manifest = "{\"id\":\"replace-me\",\"name\":\"Replace Me\",\"version\":\"1.0.0\","
            + "\"files\":["
            + string.Join(",", files.Select(file =>
                $"{{\"source\":\"{file.Name}\",\"destination\":\"{file.Name}\"}}"))
            + "]}";

        string path = Path.Combine(_root, stem + ".zip");
        using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
        using (var writer = new StreamWriter(
                   archive.CreateEntry(Packages.ManifestFileName).Open(), new UTF8Encoding(false)))
        {
            writer.Write(manifest);
        }

        foreach (var (name, body) in files)
        {
            using var writer = new StreamWriter(
                archive.CreateEntry(name, level).Open(), new UTF8Encoding(false));
            writer.Write(body);
        }

        return path;
    }
}
