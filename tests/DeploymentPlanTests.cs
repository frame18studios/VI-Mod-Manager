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
/// Behaviour that must hold before a single destination byte is touched: the plan, the disk
/// preflight, single-wrapper archives, and unloading a package that another package overrides.
/// </summary>
public sealed class DeploymentPlanTests : IDisposable
{
    private readonly string _root;

    public DeploymentPlanTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "vimm-plan-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        try
        {
            DeleteTree(_root);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Best-effort cleanup for a temp directory.
        }
    }

    [Fact]
    public void PlanSeparatesAddsAndReplacesAndReportsBytes()
    {
        ModManager manager = NewManager();
        string manifest = """
        {
          "id": "plan-mixed",
          "name": "Plan Mixed",
          "files": [
            { "source": "added.txt", "destination": "added.txt" },
            { "source": "replaced.txt", "destination": "replaced.txt" }
          ]
        }
        """;
        var (mod, _) = manager.ImportPackage(Package("plan-mixed", manifest,
            ("added.txt", "new"),
            ("replaced.txt", "fresh")));

        string target = Target();
        File.WriteAllText(Path.Combine(target, "replaced.txt"), "old");

        DeploymentPlan plan = manager.BuildPlan(mod, target);

        Assert.True(plan.CanDeploy);
        Assert.Equal(1, plan.AddCount);
        Assert.Equal(1, plan.ReplaceCount);
        Assert.Equal(Encoding.UTF8.GetByteCount("new") + Encoding.UTF8.GetByteCount("fresh"), plan.BytesToWrite);
        Assert.Equal(Encoding.UTF8.GetByteCount("old"), plan.BytesToBackup);
        Assert.Empty(plan.Blockers);
    }

    [Fact]
    public void PlanBlocksWhenTheTargetVolumeIsFullAndWritesNothing()
    {
        ModManager manager = NewManager();
        string manifest = """
        {
          "id": "plan-full",
          "name": "Plan Full",
          "files": [
            { "source": "added.txt", "destination": "added.txt" },
            { "source": "replaced.txt", "destination": "replaced.txt" }
          ]
        }
        """;
        var (mod, _) = manager.ImportPackage(Package("plan-full", manifest,
            ("added.txt", "new"),
            ("replaced.txt", "fresh")));

        string target = Target();
        string existing = Path.Combine(target, "replaced.txt");
        File.WriteAllText(existing, "old");
        manager.FreeSpaceProbe = _ => 1024;

        DeploymentPlan plan = manager.BuildPlan(mod, target);
        Assert.False(plan.CanDeploy);
        Assert.Contains(plan.Blockers, blocker =>
            blocker.Contains("free space", StringComparison.OrdinalIgnoreCase));

        PackageException exception = Assert.Throws<PackageException>(() => manager.Install(mod, target));
        Assert.Contains("free space", exception.Message, StringComparison.OrdinalIgnoreCase);

        Assert.Equal("old", File.ReadAllText(existing));
        Assert.False(File.Exists(Path.Combine(target, "added.txt")));
        Assert.Empty(Directory.EnumerateFileSystemEntries(Path.Combine(_root, "backups")));
        Assert.False(mod.Installed);
    }

    [Fact]
    public void ManifestlessArchiveStripsASingleWrapperFolder()
    {
        ModManager manager = NewManager();
        var (mod, _) = manager.ImportPackage(Package("wrapped", null,
            ("MyMod/scripts/plugin.dll", "dll"),
            ("MyMod/readme.txt", "readme")));

        List<PackageFile> files = manager.FilesFor(mod);

        Assert.Equal(new[] { "readme.txt", "scripts/plugin.dll" },
            files.Select(file => file.Destination).OrderBy(name => name, StringComparer.Ordinal).ToArray());
        Assert.All(files, file => Assert.Equal(file.Source, file.Destination));
    }

    [Fact]
    public void WrapperStrippingKeepsKnownTopLevelFolders()
    {
        ModManager manager = NewManager();
        var (mod, _) = manager.ImportPackage(Package("scripts-only", null,
            ("scripts/plugin.dll", "dll")));

        Assert.Equal("scripts/plugin.dll", Assert.Single(manager.FilesFor(mod)).Destination);
    }

    [Fact]
    public void WrapperStrippingLeavesMultipleRootsAlone()
    {
        ModManager manager = NewManager();
        var (mod, _) = manager.ImportPackage(Package("two-roots", null,
            ("Alpha/a.txt", "a"),
            ("Beta/b.txt", "b")));

        Assert.Equal(new[] { "Alpha/a.txt", "Beta/b.txt" },
            manager.FilesFor(mod).Select(file => file.Destination).OrderBy(name => name, StringComparer.Ordinal).ToArray());
    }

    [Fact]
    public void UnloadingTheLowerPriorityPackageLeavesTheWinningFileAndRestoresTheOriginalLater()
    {
        ModManager manager = NewManager();
        string target = Target();
        string shared = Path.Combine(target, "shared.bin");
        File.WriteAllText(shared, "base");

        var (first, _) = manager.ImportPackage(Shared("first", "A"));
        var (second, _) = manager.ImportPackage(Shared("second", "B"));

        manager.Install(first, target);
        manager.Install(second, target);
        Assert.Equal("B", File.ReadAllText(shared));

        int restored = manager.Uninstall(first, target);
        Assert.Equal(0, restored);
        Assert.Equal("B", File.ReadAllText(shared));
        Assert.False(first.Installed);
        Assert.True(second.Installed);

        manager.Uninstall(second, target);
        Assert.Equal("base", File.ReadAllText(shared));
    }

    [Fact]
    public void UnloadingAShadowedPackageThatAddedTheFileLetsTheWinnerDeleteIt()
    {
        ModManager manager = NewManager();
        string target = Target();
        string shared = Path.Combine(target, "shared.bin");

        var (first, _) = manager.ImportPackage(Shared("first-add", "A"));
        var (second, _) = manager.ImportPackage(Shared("second-add", "B"));

        manager.Install(first, target);
        manager.Install(second, target);
        Assert.True(File.Exists(shared));

        Assert.Equal(0, manager.Uninstall(first, target));
        Assert.Equal("B", File.ReadAllText(shared));

        manager.Uninstall(second, target);
        Assert.False(File.Exists(shared));
    }

    [Fact]
    public void UnloadingTheWinnerFirstRestoresTheShadowedPackageThenTheOriginal()
    {
        ModManager manager = NewManager();
        string target = Target();
        string shared = Path.Combine(target, "shared.bin");
        File.WriteAllText(shared, "base");

        var (first, _) = manager.ImportPackage(Shared("first-order", "A"));
        var (second, _) = manager.ImportPackage(Shared("second-order", "B"));

        manager.Install(first, target);
        manager.Install(second, target);

        Assert.Equal(1, manager.Uninstall(second, target));
        Assert.Equal("A", File.ReadAllText(shared));

        Assert.Equal(1, manager.Uninstall(first, target));
        Assert.Equal("base", File.ReadAllText(shared));
    }

    [Fact]
    public void PlanWarnsWhenThisPackageWillShadowAnInstalledOne()
    {
        ModManager manager = NewManager();
        string target = Target();
        var (first, _) = manager.ImportPackage(Shared("owner", "A"));
        var (second, _) = manager.ImportPackage(Shared("overlay", "B"));
        manager.Install(first, target);

        DeploymentPlan plan = manager.BuildPlan(second, target);

        Assert.True(plan.CanDeploy);
        Assert.Contains(plan.Warnings, warning =>
            warning.Contains(first.Name, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void FolderImportAlsoStripsASingleWrapperFolder()
    {
        ModManager manager = NewManager();
        string folder = Path.Combine(_root, "folder-mod");
        Directory.CreateDirectory(Path.Combine(folder, "Wrapped", "scripts"));
        File.WriteAllText(Path.Combine(folder, "Wrapped", "scripts", "plugin.dll"), "dll");

        var (mod, _) = manager.ImportPackage(folder);

        Assert.Equal("scripts/plugin.dll", Assert.Single(manager.FilesFor(mod)).Destination);
    }

    [Fact]
    public void UnloadingUsesActualOwnershipWhenPriorityAndDeployOrderDisagree()
    {
        ModManager manager = NewManager();
        string target = Target();
        string shared = Path.Combine(target, "shared.bin");
        File.WriteAllText(shared, "base");

        var (first, _) = manager.ImportPackage(Shared("first-reversed", "A"));
        var (second, _) = manager.ImportPackage(Shared("second-reversed", "B"));
        first.Priority = 0;
        second.Priority = 1;
        manager.Store.Save();

        // Deploy the higher-priority package first, then overwrite it with the lower-priority one.
        manager.Install(second, target);
        manager.Install(first, target);
        Assert.Equal("A", File.ReadAllText(shared));

        Assert.Equal(1, manager.Uninstall(first, target));
        Assert.Equal("B", File.ReadAllText(shared));

        Assert.Equal(1, manager.Uninstall(second, target));
        Assert.Equal("base", File.ReadAllText(shared));
    }

    [Fact]
    public void RecoveredUnloadRebasesTheBackupToThePackageStillOnDisk()
    {
        ModManager manager = NewManager();
        string target = Target();
        string shared = Path.Combine(target, "shared.bin");
        File.WriteAllText(shared, "base");

        var (first, _) = manager.ImportPackage(Shared("first-crash", "A"));
        var (second, _) = manager.ImportPackage(Shared("second-crash", "B"));
        manager.Install(first, target);
        manager.Install(second, target);
        manager.Store.Save();

        var step = new InstalledFile
        {
            Destination = "shared.bin",
            Backup = first.InstalledFiles[0].Backup,
            BackupHash = first.InstalledFiles[0].BackupHash,
            InstalledHash = first.InstalledFiles[0].InstalledHash,
            Kind = "shadowed",
        };
        new DeploymentJournalStore(Path.Combine(_root, "data")).Write(new DeploymentJournal
        {
            Operation = DeploymentJournal.UninstallOperation,
            Phase = DeploymentJournal.CommitPhase,
            ModId = first.Id,
            ModName = first.Name,
            TargetDir = target,
            InstallId = first.InstallId ?? "",
            Steps = new List<InstalledFile> { step },
            Rebases = new List<BackupRebase>
            {
                new()
                {
                    OwnerModId = second.Id,
                    Destination = "shared.bin",
                    Backup = first.InstalledFiles[0].Backup,
                    BackupHash = first.InstalledFiles[0].BackupHash,
                },
            },
        });

        var restarted = NewManager();
        Assert.Null(restarted.RecoveryWarning);
        Assert.Equal("B", File.ReadAllText(shared));

        restarted.Uninstall(restarted.Get(second.Id)!, target);
        Assert.Equal("base", File.ReadAllText(shared));
    }

    [Fact]
    public void PlanIncludesDeclaredPatchWrites()
    {
        ModManager manager = NewManager();
        string manifest = """
        {
          "id": "patch-plan",
          "name": "Patch Plan",
          "files": [ { "source": "payload.bin", "destination": "payload.bin" } ],
          "patches": [ { "file": "settings.ini", "set": { "Graphics.Quality": "high" } } ]
        }
        """;
        var (mod, _) = manager.ImportPackage(Package("patch-plan", manifest, ("payload.bin", "payload")));
        string target = Target();
        File.WriteAllText(Path.Combine(target, "settings.ini"), "[Graphics]\nQuality=low\n", new UTF8Encoding(false));

        DeploymentPlan plan = manager.BuildPlan(mod, target);

        Assert.True(plan.CanDeploy);
        DeploymentPlanEntry patch = Assert.Single(plan.Entries, entry => entry.IsPatch);
        Assert.Equal("settings.ini", patch.Destination);
        Assert.Equal("replace", patch.Action);
        Assert.True(patch.BytesToWrite > 0);
        Assert.Equal(new FileInfo(Path.Combine(target, "settings.ini")).Length, patch.BytesToBackup);
        Assert.Equal(1, plan.AddCount);
        Assert.Equal(1, plan.ReplaceCount);
    }

    [Fact]
    public void PlanBlocksAMalformedPatchTargetBeforeWriting()
    {
        ModManager manager = NewManager();
        string manifest = """
        {
          "id": "bad-patch",
          "name": "Bad Patch",
          "files": [ { "source": "payload.bin", "destination": "payload.bin" } ],
          "patches": [ { "file": "settings.xml", "set": { "config/graphics/quality": "high" } } ]
        }
        """;
        var (mod, _) = manager.ImportPackage(Package("bad-patch", manifest, ("payload.bin", "payload")));
        string target = Target();
        File.WriteAllText(Path.Combine(target, "settings.xml"), "<config><graphics></graphics></config>");

        DeploymentPlan plan = manager.BuildPlan(mod, target);

        Assert.False(plan.CanDeploy);
        Assert.Contains(plan.Blockers, blocker =>
            blocker.Contains("settings.xml", StringComparison.OrdinalIgnoreCase));
        Assert.Single(plan.Entries);
        Assert.Throws<PackageException>(() => manager.Install(mod, target));
        Assert.False(File.Exists(Path.Combine(target, "payload.bin")));
    }

    [Fact]
    public void PlanBlocksWhenADirectoryOccupiesTheDestination()
    {
        ModManager manager = NewManager();
        var (mod, _) = manager.ImportPackage(Shared("dir-destination", "payload"));
        string target = Target();
        Directory.CreateDirectory(Path.Combine(target, "shared.bin"));

        DeploymentPlan plan = manager.BuildPlan(mod, target);

        Assert.False(plan.CanDeploy);
        Assert.Contains(plan.Blockers, blocker =>
            blocker.Contains("directory exists", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void PlanChecksTheBackupVolumeSeparately()
    {
        ModManager manager = NewManager();
        string manifest = """
        {
          "id": "backup-full",
          "name": "Backup Full",
          "files": [ { "source": "payload.bin", "destination": "replaced.txt" } ]
        }
        """;
        var (mod, _) = manager.ImportPackage(Package("backup-full", manifest, ("payload.bin", "new")));

        string target = Target();
        File.WriteAllText(Path.Combine(target, "replaced.txt"), "old");
        manager.FreeSpaceProbe = path =>
            path.Replace('\\', '/').EndsWith("/backups", StringComparison.OrdinalIgnoreCase)
                ? 1024
                : long.MaxValue;

        DeploymentPlan plan = manager.BuildPlan(mod, target);

        Assert.False(plan.CanDeploy);
        Assert.Contains(plan.Blockers, blocker =>
            blocker.Contains("backup volume", StringComparison.OrdinalIgnoreCase));
        Assert.Equal("old", File.ReadAllText(Path.Combine(target, "replaced.txt")));
    }

    [Fact]
    public void AWhitespaceNormalizedEntryCanBeDeployedFromItsOriginalArchiveName()
    {
        ModManager manager = NewManager();
        var (mod, _) = manager.ImportPackage(Package("spaced-wrapper", null,
            (" MyMod/payload.bin", "payload")));
        string target = Target();

        Assert.Equal("payload.bin", Assert.Single(manager.FilesFor(mod)).Destination);
        Assert.Equal(1, manager.Install(mod, target));
        Assert.Equal("payload", File.ReadAllText(Path.Combine(target, "payload.bin")));
    }

    private string Shared(string id, string body) => Package(id, $$"""
    {
      "id": "{{id}}",
      "name": "{{id}}",
      "files": [ { "source": "payload.bin", "destination": "shared.bin" } ]
    }
    """, ("payload.bin", body));

    private string Target()
    {
        string target = Path.Combine(_root, "target");
        Directory.CreateDirectory(target);
        return target;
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

    private string Package(string stem, string? manifest, params (string Name, string Body)[] files)
    {
        string path = Path.Combine(_root, stem + ".zip");
        using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
        if (manifest is not null)
        {
            using var writer = new StreamWriter(archive.CreateEntry(Packages.ManifestFileName).Open());
            writer.Write(manifest);
        }

        foreach (var (name, body) in files)
        {
            using var writer = new StreamWriter(archive.CreateEntry(name).Open());
            writer.Write(body);
        }

        return path;
    }

    private static void DeleteTree(string directory)
    {
        if (!Directory.Exists(directory))
        {
            return;
        }

        foreach (string entry in Directory.EnumerateFileSystemEntries(directory))
        {
            FileAttributes attributes = File.GetAttributes(entry);
            if ((attributes & FileAttributes.Directory) != 0)
            {
                DeleteTree(entry);
            }
            else
            {
                File.Delete(entry);
            }
        }

        Directory.Delete(directory);
    }
}
