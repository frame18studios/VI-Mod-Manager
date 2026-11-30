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
/// Audit compares deployed files with the bytes the package recorded and never writes. Repair
/// re-extracts only missing or changed payload files through a staged, atomic replacement.
/// </summary>
public sealed class DeploymentAuditTests : IDisposable
{
    private readonly string _root;

    public DeploymentAuditTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "vimm-audit-" + Guid.NewGuid().ToString("N"));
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
    public void AuditFindsMissingAndModifiedFilesAndRepairRestoresThem()
    {
        ModManager manager = NewManager();
        var (mod, _) = manager.ImportPackage(Package("audit", """
        {
          "id": "audit",
          "name": "Audit",
          "files": [
            { "source": "a.txt", "destination": "a.txt" },
            { "source": "b.txt", "destination": "dir/b.txt" }
          ]
        }
        """, ("a.txt", "alpha"), ("b.txt", "beta")));

        string target = Target();
        manager.Install(mod, target);
        Assert.True(manager.Audit(mod, target).IsClean);

        string first = Path.Combine(target, "a.txt");
        string second = Path.Combine(target, "dir", "b.txt");
        File.WriteAllText(first, "tampered");
        File.Delete(second);

        DeploymentAudit audit = manager.Audit(mod, target);

        Assert.Equal(0, audit.Verified);
        Assert.Equal(1, audit.Modified);
        Assert.Equal(1, audit.Missing);
        Assert.Equal(2, audit.NeedsRepair);
        Assert.Equal("modified", audit.Files.Single(file => file.Destination == "a.txt").State);
        Assert.Equal("missing", audit.Files.Single(file => file.Destination == "dir/b.txt").State);
        Assert.Equal("tampered", File.ReadAllText(first));

        Assert.Equal(2, manager.Repair(mod, target));
        Assert.Equal("alpha", File.ReadAllText(first));
        Assert.Equal("beta", File.ReadAllText(second));
        Assert.True(manager.Audit(mod, target).IsClean);
        Assert.Equal(2, mod.InstalledFiles.Count(file => !string.IsNullOrEmpty(file.InstalledHash)));
    }

    [Fact]
    public void RepairSkipsGeneratedConfigAndLeavesTheSyncPathInCharge()
    {
        ModManager manager = NewManager();
        var (mod, _) = manager.ImportPackage(Package("audit-config", """
        {
          "id": "audit-config",
          "name": "Audit Config",
          "settings": [ { "key": "mode", "type": "text", "default": "on" } ],
          "config": { "file": "cfg.json" },
          "files": [ { "source": "a.txt", "destination": "a.txt" } ]
        }
        """, ("a.txt", "payload")));

        string target = Target();
        manager.Install(mod, target);
        string configPath = Path.Combine(target, "cfg.json");
        File.WriteAllText(configPath, """{"mode":"edited elsewhere"}""");

        // The generated config is reported, but repair leaves it to ApplyConfig instead of
        // overwriting hand-edited values with the library copy.
        DeploymentAudit audit = manager.Audit(mod, target);
        Assert.Equal(1, audit.Modified);

        Assert.Equal(0, manager.Repair(mod, target));
        Assert.Equal("""{"mode":"edited elsewhere"}""", File.ReadAllText(configPath));
    }

    [Fact]
    public void AuditRequiresADeployedPackage()
    {
        ModManager manager = NewManager();
        var (mod, _) = manager.ImportPackage(Package("audit-idle", """
        { "id": "audit-idle", "name": "Idle", "files": [ { "source": "a.txt", "destination": "a.txt" } ] }
        """, ("a.txt", "payload")));

        string target = Target();
        Assert.Throws<InvalidOperationException>(() => manager.Audit(mod, target));
        Assert.Throws<InvalidOperationException>(() => manager.Repair(mod, target));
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

    private string Package(string stem, string manifest, params (string Name, string Body)[] files)
    {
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
                archive.CreateEntry(name).Open(), new UTF8Encoding(false));
            writer.Write(body);
        }

        return path;
    }
}
