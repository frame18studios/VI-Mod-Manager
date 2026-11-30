using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using ViModManager.Core;
using ViModManager.Models;
using Xunit;

namespace ViModManager.Tests;

/// <summary>
/// Crash recovery for operations that touch a merged config: prepare-phase installs roll back to
/// the true originals, commit-phase installs adopt the merged bytes after hash checks, and config
/// updates restore the last good merged file instead of deleting or mangling it.
/// </summary>
public sealed class CrashRecoveryTests : IDisposable
{
    private readonly string _root;

    public CrashRecoveryTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "vimm-crash-" + Guid.NewGuid().ToString("N"));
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
    public void InterruptedInstallWithMergedConfigRollsBackToTheOriginals()
    {
        string data = DataPath();
        ModManager manager = NewManager(data);
        var (mod, _) = manager.ImportPackage(Package("crash-install", """
        {"id":"crash-install","name":"Crash Install","settings":[{"key":"mode","type":"text","default":"on"}],"config":{"file":"cfg.json"},"files":[{"source":"a.txt","destination":"a.txt"}]}
        """, ("a.txt", "payload")));

        string target = Path.Combine(_root, "crash-install-target");
        Directory.CreateDirectory(target);
        string payloadPath = Path.Combine(target, "a.txt");
        string configPath = Path.Combine(target, "cfg.json");
        const string originalPayload = "original";
        const string originalConfig = """{"other":1,"mode":"old"}""";
        File.WriteAllText(payloadPath, originalPayload);
        File.WriteAllText(configPath, originalConfig);

        string payloadBackup = StoreBlob(payloadPath);
        string configBackup = StoreBlob(configPath);
        string payloadBackupHash = Hashing.Sha256File(ResolveBlob(payloadBackup));
        string configBackupHash = Hashing.Sha256File(ResolveBlob(configBackup));

        // Simulate a crash after both writes landed but before the install committed.
        File.WriteAllText(payloadPath, "payload");
        File.WriteAllText(configPath, """{"other":1,"mode":"on"}""");
        new DeploymentJournalStore(data).Write(new DeploymentJournal
        {
            Operation = DeploymentJournal.InstallOperation,
            Phase = DeploymentJournal.PreparePhase,
            ModId = mod.Id,
            ModName = mod.Name,
            TargetDir = target,
            InstallId = "crash-install",
            Steps =
            {
                new InstalledFile
                {
                    Destination = "a.txt",
                    Backup = payloadBackup,
                    BackupHash = payloadBackupHash,
                    InstalledHash = Hashing.Sha256File(payloadPath),
                },
                new InstalledFile
                {
                    Destination = "cfg.json",
                    Backup = configBackup,
                    BackupHash = configBackupHash,
                    InstalledHash = Hashing.Sha256File(configPath),
                    Kind = "config",
                },
            },
        });

        ModManager recovered = NewManager(data);
        Assert.Null(recovered.RecoveryWarning);
        Assert.Equal(originalPayload, File.ReadAllText(payloadPath));
        Assert.Equal(originalConfig, File.ReadAllText(configPath));
        Assert.False(File.Exists(Path.Combine(data, "deployment-journal.json")));
        Assert.False(recovered.Get(mod.Id)!.Installed);
    }

    [Fact]
    public void CommittedInstallRecoveryAdoptsTheMergedConfigAfterHashChecks()
    {
        string data = DataPath();
        ModManager manager = NewManager(data);
        var (mod, _) = manager.ImportPackage(Package("crash-commit", """
        {"id":"crash-commit","name":"Crash Commit","settings":[{"key":"mode","type":"text","default":"on"}],"config":{"file":"cfg.json"},"files":[{"source":"a.txt","destination":"a.txt"}]}
        """, ("a.txt", "payload")));

        string target = Path.Combine(_root, "crash-commit-target");
        Directory.CreateDirectory(target);
        string payloadPath = Path.Combine(target, "a.txt");
        string configPath = Path.Combine(target, "cfg.json");
        File.WriteAllText(configPath, """{"other":1,"mode":"old"}""");

        string configBackup = StoreBlob(configPath);
        string configBackupHash = Hashing.Sha256File(ResolveBlob(configBackup));
        File.WriteAllText(payloadPath, "payload");
        File.WriteAllText(configPath, """{"other":1,"mode":"on"}""");

        new DeploymentJournalStore(data).Write(new DeploymentJournal
        {
            Operation = DeploymentJournal.InstallOperation,
            Phase = DeploymentJournal.CommitPhase,
            ModId = mod.Id,
            ModName = mod.Name,
            TargetDir = target,
            InstallId = "crash-commit",
            Steps =
            {
                new InstalledFile
                {
                    Destination = "a.txt",
                    InstalledHash = Hashing.Sha256File(payloadPath),
                },
                new InstalledFile
                {
                    Destination = "cfg.json",
                    Backup = configBackup,
                    BackupHash = configBackupHash,
                    InstalledHash = Hashing.Sha256File(configPath),
                    Kind = "config",
                },
            },
        });

        ModManager recovered = NewManager(data);
        Assert.Null(recovered.RecoveryWarning);
        Assert.True(recovered.Get(mod.Id)!.Installed);
        JsonObject written = JsonNode.Parse(File.ReadAllText(configPath))!.AsObject();
        Assert.Equal(1, written["other"]!.GetValue<int>());
        Assert.Equal("on", written["mode"]!.GetValue<string>());

        // Tampering with the committed merged config is refused until it is restored.
        new DeploymentJournalStore(data).Write(new DeploymentJournal
        {
            Operation = DeploymentJournal.InstallOperation,
            Phase = DeploymentJournal.CommitPhase,
            ModId = mod.Id,
            ModName = mod.Name,
            TargetDir = target,
            InstallId = "crash-commit",
            Steps =
            {
                new InstalledFile
                {
                    Destination = "cfg.json",
                    InstalledHash = Hashing.Sha256File(configPath),
                    Kind = "config",
                },
            },
        });
        File.WriteAllText(configPath, """{"other":1,"mode":"tampered"}""");
        ModManager blocked = NewManager(data);
        Assert.NotNull(blocked.RecoveryWarning);
        Assert.Contains("changed", blocked.RecoveryWarning, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void CommittedConfigRecoveryKeepsMergedKeysAndVerifiesTheWrittenFile()
    {
        string data = DataPath();
        ModManager manager = NewManager(data);
        var (mod, _) = manager.ImportPackage(Package("crash-config", """
        {"id":"crash-config","name":"Crash Config","settings":[{"key":"mode","type":"text","default":"on"}],"config":{"file":"cfg.json"},"files":[{"source":"a.txt","destination":"a.txt"}]}
        """, ("a.txt", "payload")));

        string target = Path.Combine(_root, "crash-config-target");
        Directory.CreateDirectory(target);
        string configPath = Path.Combine(target, "cfg.json");
        File.WriteAllText(configPath, """{"other":1,"mode":"old"}""");
        manager.Install(mod, target);

        InstalledFile config = Assert.Single(mod.InstalledFiles, file => file.Kind == "config");
        string body = File.ReadAllText(configPath);
        new DeploymentJournalStore(data).Write(new DeploymentJournal
        {
            Operation = DeploymentJournal.ConfigOperation,
            Phase = DeploymentJournal.CommitPhase,
            ModId = mod.Id,
            ModName = mod.Name,
            TargetDir = target,
            InstallId = mod.InstallId ?? "",
            Steps = { config },
        });

        File.Delete(configPath);
        ModManager blocked = NewManager(data);
        Assert.NotNull(blocked.RecoveryWarning);
        Assert.Contains("missing", blocked.RecoveryWarning, StringComparison.OrdinalIgnoreCase);

        File.WriteAllText(configPath, body);
        ModManager recovered = NewManager(data);
        Assert.Null(recovered.RecoveryWarning);
        JsonObject written = JsonNode.Parse(File.ReadAllText(configPath))!.AsObject();
        Assert.Equal(1, written["other"]!.GetValue<int>());
        Assert.Equal("on", written["mode"]!.GetValue<string>());
    }

    [Fact]
    public void FailedConfigUpdateRestoresTheMergedFileIncludingUnrelatedKeys()
    {
        string data = DataPath();
        ModManager manager = NewManager(data);
        var (mod, _) = manager.ImportPackage(Package("crash-update", """
        {"id":"crash-update","name":"Crash Update","settings":[{"key":"mode","type":"text","default":"first"}],"config":{"file":"cfg.json"},"files":[{"source":"a.txt","destination":"a.txt"}]}
        """, ("a.txt", "payload")));

        string target = Path.Combine(_root, "crash-update-target");
        Directory.CreateDirectory(target);
        string configPath = Path.Combine(target, "cfg.json");
        File.WriteAllText(configPath, """{"other":1,"mode":"first"}""");
        manager.Install(mod, target);

        manager.SaveConfig(mod, new Dictionary<string, string> { ["mode"] = "second" });
        manager.ApplyConfig(mod, target);
        InstalledFile current = Assert.Single(mod.InstalledFiles, file => file.Kind == "config");
        Assert.Equal("second", JsonNode.Parse(File.ReadAllText(configPath))!["mode"]!.GetValue<string>());

        // Crash after the destination was replaced but before the update committed.
        new DeploymentJournalStore(data).Write(new DeploymentJournal
        {
            Operation = DeploymentJournal.ConfigOperation,
            Phase = DeploymentJournal.PreparePhase,
            ModId = mod.Id,
            ModName = mod.Name,
            TargetDir = target,
            InstallId = mod.InstallId ?? "",
            Steps =
            {
                new InstalledFile
                {
                    Destination = "cfg.json",
                    TransactionBackup = current.TransactionBackup,
                    TransactionBackupHash = current.TransactionBackupHash,
                    InstalledHash = Hashing.Sha256File(configPath),
                    Kind = "config",
                },
            },
        });
        File.WriteAllText(configPath, "half-written config");

        ModManager recovered = NewManager(data);
        Assert.Null(recovered.RecoveryWarning);
        JsonObject restored = JsonNode.Parse(File.ReadAllText(configPath))!.AsObject();
        Assert.Equal("first", restored["mode"]!.GetValue<string>());
        Assert.Equal(1, restored["other"]!.GetValue<int>());
        Assert.DoesNotContain("half-written", File.ReadAllText(configPath), StringComparison.Ordinal);
    }

    private string DataPath()
    {
        string data = Path.Combine(_root, "data");
        Directory.CreateDirectory(data);
        return data;
    }

    private ModManager NewManager(string data) => new(
        new JsonStore<ModDatabase>(Path.Combine(data, "mods.json")),
        new JsonStore<HistoryDatabase>(Path.Combine(data, "history.json")),
        Path.Combine(_root, "mods"),
        Path.Combine(_root, "backups"));

    private string BackupsDir => Path.Combine(_root, "backups");

    /// <summary>Places a copy of the file in the content-addressed store, like a deploy backup.</summary>
    private string StoreBlob(string source)
    {
        string hash = Hashing.Sha256File(source);
        string relative = $"blobs/{hash[..2]}/{hash}";
        string blob = ResolveBlob(relative);
        Directory.CreateDirectory(Path.GetDirectoryName(blob)!);
        File.Copy(source, blob, true);
        return relative;
    }

    private string ResolveBlob(string relative) =>
        Path.Combine(BackupsDir, relative.Replace('/', Path.DirectorySeparatorChar));

    private string Package(string stem, string? manifest, params (string Name, string Body)[] files)
    {
        string path = Path.Combine(_root, stem + ".zip");
        using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
        if (manifest is not null)
        {
            using var writer = new StreamWriter(
                archive.CreateEntry(Packages.ManifestFileName).Open(), new UTF8Encoding(false));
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
