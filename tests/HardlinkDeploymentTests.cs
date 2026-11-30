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
/// Hard-link deployment is opt-in and shares one payload copy per identical hash. Replacing an
/// existing destination (or any platform without link support) falls back to an ordinary copy, so
/// deployed bytes and unload behavior never depend on the optimization.
/// </summary>
public sealed class HardlinkDeploymentTests : IDisposable
{
    private readonly string _root;

    public HardlinkDeploymentTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "vimm-link-" + Guid.NewGuid().ToString("N"));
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
    public void HardLinkDeploymentKeepsOnePayloadCopyAndUnloadsCleanly()
    {
        if (!PayloadLinks.PlatformSupported)
        {
            return;
        }

        ModManager manager = NewManager();
        manager.UseTargetHardLinks = true;
        var (mod, _) = manager.ImportPackage(Package("linked", ("payload.bin", "payload")));

        string target = Target();
        manager.Install(mod, target);

        string deployed = Path.Combine(target, "payload.bin");
        Assert.Equal("payload", File.ReadAllText(deployed));

        string hash = mod.InstalledFiles.Single().InstalledHash;
        string blob = Path.Combine(manager.PayloadDir, hash[..2], hash);
        Assert.True(File.Exists(blob), "the payload cache should hold the shared copy");
        Assert.Equal(File.ReadAllBytes(blob), File.ReadAllBytes(deployed));

        manager.Uninstall(mod, target);
        Assert.False(File.Exists(deployed));
        Assert.True(File.Exists(blob), "the cache copy is not part of the unload");
    }

    [Fact]
    public void HardLinkFallbackReplacesExistingFilesAndRestoresTheOriginal()
    {
        ModManager manager = NewManager();
        manager.UseTargetHardLinks = true;
        var (mod, _) = manager.ImportPackage(Package("overwrite", ("payload.bin", "new bytes")));

        string target = Target();
        string deployed = Path.Combine(target, "payload.bin");
        File.WriteAllText(deployed, "original");

        manager.Install(mod, target);
        Assert.Equal("new bytes", File.ReadAllText(deployed));

        manager.Uninstall(mod, target);
        Assert.Equal("original", File.ReadAllText(deployed));
    }

    [Fact]
    public void StorageReportCountsPackagesAndBackupsWithoutTouchingTheTarget()
    {
        ModManager manager = NewManager();
        var (mod, _) = manager.ImportPackage(Package("usage", ("payload.bin", "new")));
        string target = Target();
        string deployed = Path.Combine(target, "payload.bin");
        File.WriteAllText(deployed, "original");
        manager.Install(mod, target);

        StorageUsage usage = manager.MeasureStorage();

        Assert.Equal(1, usage.Packages);
        Assert.True(usage.ModsBytes > 0);
        Assert.True(usage.BackupsBytes > 0);
        Assert.Equal(1, usage.BackupBlobs);
        Assert.Equal("new", File.ReadAllText(deployed));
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

    /// <summary>A manifest-less package with one loose entry, so auto-deploy maps it by name.</summary>
    private string Package(string stem, params (string Name, string Body)[] files)
    {
        string path = Path.Combine(_root, stem + ".zip");
        using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (var (name, body) in files)
        {
            using var writer = new StreamWriter(
                archive.CreateEntry(name).Open(), new UTF8Encoding(false));
            writer.Write(body);
        }

        return path;
    }
}
