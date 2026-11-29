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
/// End-to-end coverage for the v0.3 seams: inert OIV translation, pre-deploy guards,
/// content-addressed backups and cache-safe hashing.
/// </summary>
public sealed class V03IntegrationTests : IDisposable
{
    private readonly string _root;

    public V03IntegrationTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "vimm-v03-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Best-effort cleanup only.
        }
    }

    [Fact]
    public void OivLooseAddsImportAndDeployWithoutRunningTheScript()
    {
        ModManager manager = NewManager();
        string path = Oiv("loose.oiv", """
            <assembly xmlns="urn:schemas-microsoft-com:asm.v1">
              <name>OIV Demo</name>
              <version>2.0</version>
              <author>Test</author>
              <description>Loose only</description>
              <files>
                <add source="content/readme.txt">readme.txt</add>
              </files>
            </assembly>
            """, ("content/readme.txt", "loose payload"));

        var (mod, _) = manager.ImportPackage(path);

        Assert.Equal("OIV Demo", mod.Name);
        Assert.Equal("2.0", mod.Version);
        Assert.True(mod.AutoDeploy);
        Assert.Equal(new PackageFile("content/readme.txt", "readme.txt"), Assert.Single(manager.FilesFor(mod)));

        string target = Target();
        Assert.Equal(1, manager.Install(mod, target));
        Assert.Equal("loose payload", File.ReadAllText(Path.Combine(target, "readme.txt")));
    }

    [Fact]
    public void OivArchiveCommandsAreRefusedWithoutRegisteringAPackage()
    {
        ModManager manager = NewManager();
        string path = Oiv("archive.oiv", """
            <assembly xmlns="urn:schemas-microsoft-com:asm.v1">
              <files>
                <archive source="x64e.rpf">
                  <add source="content/p.bin">x64e/p.bin</add>
                </archive>
              </files>
            </assembly>
            """, ("content/p.bin", "payload"));

        PackageException exception = Assert.Throws<PackageException>(() => manager.ImportPackage(path));

        Assert.Contains("no loose files", exception.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("archive editing is not supported", exception.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(manager.ListMods());
    }

    [Fact]
    public void PlanBlocksAPlayingProcessInsideTheTarget()
    {
        ModManager manager = NewManager();
        var (mod, _) = manager.ImportPackage(Package("guarded", null, ("payload.bin", "data")));
        string target = Target();
        manager.RunningProcessProbe = () => new[] { Path.Combine(target, "game_scarlett_master.exe") };

        DeploymentPlan plan = manager.BuildPlan(mod, target);

        Assert.False(plan.CanDeploy);
        Assert.Contains(plan.Blockers, blocker =>
            blocker.Contains("Close game_scarlett_master.exe", StringComparison.OrdinalIgnoreCase));

        Assert.Throws<PackageException>(() => manager.Install(mod, target));
        Assert.False(File.Exists(Path.Combine(target, "payload.bin")));
    }

    [Fact]
    public void IdenticalOriginalsShareOneBackupBlobAndOrphansArePruned()
    {
        ModManager manager = NewManager();
        string target = Target();
        File.WriteAllText(Path.Combine(target, "a.txt"), "original");
        File.WriteAllText(Path.Combine(target, "b.txt"), "original");

        var (first, _) = manager.ImportPackage(Package("backup-a", null, ("payload.bin", "A")));
        var (second, _) = manager.ImportPackage(Package("backup-b", null, ("payload.bin", "B")));

        // Auto-deploy files are editable records on the package, so point them at two different
        // destinations that hold the same original bytes.
        first.AutoFiles = new List<AutoFile> { new() { Source = "payload.bin", Destination = "a.txt" } };
        second.AutoFiles = new List<AutoFile> { new() { Source = "payload.bin", Destination = "b.txt" } };

        manager.Install(first, target);
        manager.Install(second, target);

        string blobRoot = Path.Combine(_root, "backups", "blobs");
        string[] blobs = Directory.Exists(blobRoot)
            ? Directory.EnumerateFiles(blobRoot, "*", SearchOption.AllDirectories).ToArray()
            : Array.Empty<string>();
        Assert.Single(blobs);
        Assert.Equal(first.InstalledFiles.Single().Backup, second.InstalledFiles.Single().Backup);

        manager.Uninstall(first, target);
        Assert.Single(Directory.EnumerateFiles(blobRoot, "*", SearchOption.AllDirectories));

        manager.Uninstall(second, target);
        Assert.Empty(Directory.EnumerateFiles(blobRoot, "*", SearchOption.AllDirectories));
    }

    [Fact]
    public void CopyHashMatchesTheWrittenBytesAndCacheTracksReplacement()
    {
        string source = Path.Combine(_root, "source.bin");
        string copy = Path.Combine(_root, "copy.bin");
        byte[] payload = Enumerable.Range(0, 200_000).Select(index => (byte)(index % 251)).ToArray();
        File.WriteAllBytes(source, payload);

        string streamed = Hashing.CopyFileWithHash(source, copy);

        Assert.Equal(Hashing.Sha256File(source), streamed);
        Assert.Equal(Hashing.Sha256File(copy), streamed);

        var cache = new PackageCache();
        string firstHash = cache.Sha256For(source);
        Assert.Equal(streamed, firstHash);

        File.WriteAllText(source, "replaced with a different length");
        Assert.NotEqual(firstHash, cache.Sha256For(source));
    }

    [Fact]
    public void ConflictsIncludeManifestFreeAutoDeployPackagesAndCarryIds()
    {
        ModManager manager = NewManager();
        var (first, _) = manager.ImportPackage(Package("auto-one", null, ("payload.bin", "one")));
        var (second, _) = manager.ImportPackage(Package("auto-two", null, ("payload.bin", "two")));
        first.AutoFiles = new List<AutoFile> { new() { Source = "payload.bin", Destination = "shared.bin" } };
        second.AutoFiles = new List<AutoFile> { new() { Source = "payload.bin", Destination = "shared.bin" } };

        Conflict conflict = Assert.Single(manager.Conflicts());

        Assert.Equal("shared.bin", conflict.Destination);
        Assert.Equal(first.Id, conflict.FirstId);
        Assert.Equal(second.Id, conflict.SecondId);
    }

    [Fact]
    public void ConfigResyncPrunesSupersededTransactionSnapshots()
    {
        ModManager manager = NewManager();
        var (mod, _) = manager.ImportPackage(Package("cfg", """
            {"id":"cfg","name":"Cfg","settings":[{"key":"mode","type":"text","default":"first"}],"config":{"file":"cfg.json"},"files":[{"source":"a.txt","destination":"a.txt"}]}
            """, ("a.txt", "payload")));
        string target = Target();
        manager.Install(mod, target);

        manager.SaveConfig(mod, new Dictionary<string, string> { ["mode"] = "second" });
        manager.ApplyConfig(mod, target);
        manager.SaveConfig(mod, new Dictionary<string, string> { ["mode"] = "third" });
        manager.ApplyConfig(mod, target);

        string backupRoot = Path.Combine(_root, "backups");
        string[] snapshots = Directory.EnumerateFiles(backupRoot, "*", SearchOption.AllDirectories)
            .Where(path => path.Replace('\\', '/').Contains("/transaction-", StringComparison.OrdinalIgnoreCase))
            .ToArray();
        string current = Assert.Single(snapshots);
        InstalledFile entry = Assert.Single(mod.InstalledFiles, file => file.Kind == "config");
        Assert.Equal(entry.TransactionBackup, Path.GetRelativePath(backupRoot, current).Replace('\\', '/'));
    }

    [Fact]
    public void SettingsNormalizeClampsTheManualDownloadCeiling()
    {
        var settings = new AppSettings { MaxDownloadMb = 999_999, RecentLinks = null! };
        settings.Normalize();
        Assert.Equal(AppSettings.MaxDownloadMbLimit, settings.MaxDownloadMb);
        Assert.NotNull(settings.RecentLinks);

        settings.MaxDownloadMb = 1;
        settings.Normalize();
        Assert.Equal(AppSettings.MinDownloadMb, settings.MaxDownloadMb);
    }

    [Fact]
    public void InstallHintRecognizesTheCurrentExternalRunnerExecutable()
    {
        string target = Target();
        File.WriteAllText(Path.Combine(target, "game_scarlett_master.exe"), "not executed");

        var hint = Assert.Single(GameLocator.InspectFolder(target));

        Assert.Contains("Xbox build via external runner", hint.Edition, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("Selected folder", hint.Source);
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

    private string Target()
    {
        string target = Path.Combine(_root, "target-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(target);
        return target;
    }

    private string Oiv(string name, string assembly, params (string Entry, string Body)[] files)
    {
        string path = Path.Combine(_root, name);
        using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
        using (var writer = new StreamWriter(archive.CreateEntry("assembly.xml").Open(), new UTF8Encoding(false)))
        {
            writer.Write(assembly);
        }

        foreach ((string entry, string body) in files)
        {
            using var writer = new StreamWriter(archive.CreateEntry(entry).Open(), new UTF8Encoding(false));
            writer.Write(body);
        }

        return path;
    }

    private string Package(string name, string? manifest, params (string Entry, string Body)[] files)
    {
        string path = Path.Combine(_root, name + ".zip");
        using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
        if (manifest is not null)
        {
            using var writer = new StreamWriter(archive.CreateEntry(Packages.ManifestFileName).Open(), new UTF8Encoding(false));
            writer.Write(manifest);
        }

        foreach ((string entry, string body) in files)
        {
            using var writer = new StreamWriter(archive.CreateEntry(entry).Open(), new UTF8Encoding(false));
            writer.Write(body);
        }

        return path;
    }
}
