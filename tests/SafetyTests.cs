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
/// Data safety: versioned schemas with legacy migration + newer-root refusal, baseline drift,
/// trash, and one-step undo.
/// </summary>
public sealed class SafetyTests : IDisposable
{
    private readonly string _root;

    public SafetyTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "vimm-safety-" + Guid.NewGuid().ToString("N"));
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
            // best-effort temp cleanup
        }
    }

    // ------------------------------------------------------------- schema

    [Fact]
    public void LegacyUnversionedDocumentIsReadAsVersionZeroAndMigratedOnSave()
    {
        string data = Path.Combine(_root, "data");
        Directory.CreateDirectory(data);
        string path = Path.Combine(data, "mods.json");
        File.WriteAllText(path, """{"mods":[],"fileOverrides":[]}""");

        var store = new JsonStore<ModDatabase>(path);
        Assert.Empty(store.Current.Mods);

        // Reading legacy data does not force a rewrite until a normal save.
        store.Update(_ => { });

        string written = File.ReadAllText(path);
        Assert.Contains("\"schemaVersion\": 1", written);
        Assert.Contains("\"data\"", written);
    }

    [Fact]
    public void VersionedEnvelopeRoundTripsAndPreservesUnknownFields()
    {
        string data = Path.Combine(_root, "data");
        Directory.CreateDirectory(data);
        string path = Path.Combine(data, "mods.json");

        var store = new JsonStore<ModDatabase>(path);
        store.Update(database => database.Mods.Add(new ModRecord { Id = "x", Name = "X", Package = "x.zip" }));

        // Inject an unknown top-level field inside data; it should survive a re-save.
        string raw = File.ReadAllText(path);
        raw = raw.Replace("\"mods\":", "\"futureField\": 42,\"mods\":", StringComparison.Ordinal);
        File.WriteAllText(path, raw);

        var reopened = new JsonStore<ModDatabase>(path);
        reopened.Update(database => database.Mods[0].Name = "Y");
        Assert.Contains("futureField", File.ReadAllText(path));
    }

    [Fact]
    public void NewerSchemaIsRefusedAndRootIsNotModified()
    {
        string data = Path.Combine(_root, "data");
        Directory.CreateDirectory(data);
        string path = Path.Combine(data, "mods.json");
        const string newer = """{"schemaVersion":999,"data":{"mods":[],"fileOverrides":[]}}""";
        File.WriteAllText(path, newer);

        Assert.Throws<UnsupportedDataSchemaException>(() => new JsonStore<ModDatabase>(path));
        Assert.Equal(newer, File.ReadAllText(path));
        Assert.Empty(Directory.GetFiles(data, "*.corrupt-*"));
    }

    [Fact]
    public void EnsureSupportedRefusesNewerRootBeforeAnyWrite()
    {
        string data = Path.Combine(_root, "data");
        Directory.CreateDirectory(data);
        string path = Path.Combine(data, "history.json");
        const string newer = """{"schemaVersion":5,"data":{"entries":[]}}""";
        File.WriteAllText(path, newer);

        string before = Directory.Exists(data) ? string.Join("|", Directory.GetFiles(data)) : "";

        Assert.Throws<UnsupportedDataSchemaException>(() => DataSchema.EnsureSupported(data));

        Assert.Equal(newer, File.ReadAllText(path));
        Assert.Equal(before, string.Join("|", Directory.GetFiles(data)));
    }

    [Fact]
    public void CorruptIsolatedJsonIsStillQuarantinedNotTreatedAsNewer()
    {
        string data = Path.Combine(_root, "data");
        Directory.CreateDirectory(data);
        string path = Path.Combine(data, "mods.json");
        File.WriteAllText(path, "{ this is not json ");

        var store = new JsonStore<ModDatabase>(path);
        Assert.Empty(store.Current.Mods);
        Assert.Single(Directory.GetFiles(data, "mods.json.corrupt-*"));
    }

    [Fact]
    public void AppServicesRefusesNewerRootWithoutCreatingDefaults()
    {
        string root = Path.Combine(_root, "app-root-" + Guid.NewGuid().ToString("N"));
        string data = Path.Combine(root, "data");
        Directory.CreateDirectory(data);
        string path = Path.Combine(data, "settings.json");
        const string newer = """{"schemaVersion":42,"data":{}}""";
        File.WriteAllText(path, newer);

        string[] before = Directory.GetFileSystemEntries(data, "*", SearchOption.AllDirectories);

        // The schema gate must fire before any store is constructed or written.
        Assert.Throws<UnsupportedDataSchemaException>(() => new ViModManager.AppServices(root));
        Assert.Equal(newer, File.ReadAllText(path));
        Assert.Equal(
            before.OrderBy(p => p, StringComparer.OrdinalIgnoreCase),
            Directory.GetFileSystemEntries(data, "*", SearchOption.AllDirectories).OrderBy(p => p, StringComparer.OrdinalIgnoreCase));
        // No mods/backups defaults were created outside data either.
        Assert.False(Directory.Exists(Path.Combine(root, "mods")));
        Assert.False(Directory.Exists(Path.Combine(root, "backups")));
    }

    // ----------------------------------------------------------- baseline

    [Fact]
    public void BaselineRecordsOriginalAndDetectsExternalDrift()
    {
        string data = DataDir();
        ModManager manager = Manager(data);
        string target = TargetDir();
        var (mod, _) = manager.ImportPackage(Package("base", null, ("a.txt", "modded")));

        string dest = Path.Combine(target, "a.txt");
        File.WriteAllText(dest, "original");
        manager.Install(mod, target);

        BaselineRecord? baseline = manager.Baselines.Find(mod.Id);
        Assert.NotNull(baseline);
        BaselineFile file = Assert.Single(baseline!.Files);
        Assert.True(file.OriginalExisted);
        Assert.Equal(Sha256("original"), file.OriginalHash, ignoreCase: true);
        Assert.Equal(Sha256("modded"), file.DeployedHash, ignoreCase: true);

        // Not drifted while the deployed bytes are intact.
        Assert.False(manager.DetectBaselineDrift(mod, target).IsDrifted);

        // External edit -> drift.
        File.WriteAllText(dest, "tampered");
        BaselineDrift drift = manager.DetectBaselineDrift(mod, target);
        Assert.True(drift.IsDrifted);
        Assert.Contains(drift.Files, f => f.State == "changed");

        // Unloading is blocked while drifted.
        Assert.Throws<InvalidOperationException>(() => manager.Uninstall(mod, target));
        Assert.Equal("tampered", File.ReadAllText(dest));
    }

    [Fact]
    public void BaselineRecordsNewlyCreatedFileAndDetectsMissing()
    {
        string data = DataDir();
        ModManager manager = Manager(data);
        string target = TargetDir();
        var (mod, _) = manager.ImportPackage(Package("newfile", null, ("a.txt", "modded")));

        manager.Install(mod, target); // target had no a.txt
        BaselineFile file = Assert.Single(manager.Baselines.Find(mod.Id)!.Files);
        Assert.False(file.OriginalExisted);

        File.Delete(Path.Combine(target, "a.txt"));
        Assert.True(manager.DetectBaselineDrift(mod, target).IsDrifted);
        Assert.Contains(manager.DetectBaselineDrift(mod, target).Files, f => f.State == "missing");
    }

    // -------------------------------------------------------------- trash

    [Fact]
    public void RemoveMovesPackageToTrashInsteadOfDeleting()
    {
        string data = DataDir();
        ModManager manager = Manager(data);
        var (mod, _) = manager.ImportPackage(Package("trashme", null, ("a.txt", "payload")));
        string packagePath = Path.Combine(manager.ModsDir, mod.Package);

        manager.Remove(mod);

        Assert.DoesNotContain(manager.ListMods(), m => m.Id == mod.Id);
        Assert.False(File.Exists(packagePath)); // moved, not left behind
        TrashEntry trash = Assert.Single(manager.ListTrash(), e => e.Kind == "package");
        Assert.True(File.Exists(manager.Trash.PathFor(trash)));
        Assert.Equal(UndoKinds.Remove, manager.UndoKind);
    }

    [Fact]
    public void UndoRemoveRestoresPackageAndRecord()
    {
        string data = DataDir();
        ModManager manager = Manager(data);
        var (mod, _) = manager.ImportPackage(Package("undo-remove", null, ("a.txt", "payload")));
        string packagePath = Path.Combine(manager.ModsDir, mod.Package);
        byte[] originalBytes = File.ReadAllBytes(packagePath);

        manager.Remove(mod);
        Assert.False(File.Exists(packagePath));
        Assert.DoesNotContain(manager.ListMods(), m => m.Id == mod.Id);

        UndoOutcome outcome = manager.UndoLast();
        Assert.True(outcome.Success, outcome.Message);
        Assert.Equal(UndoKinds.Remove, outcome.Kind);
        Assert.Contains(manager.ListMods(), m => m.Id == mod.Id);
        Assert.True(File.Exists(packagePath));
        Assert.Equal(originalBytes, File.ReadAllBytes(packagePath));
        Assert.Null(manager.UndoLabel); // one-step: nothing left to undo
    }

    [Fact]
    public void UndoRemoveRefusesWhenTheTrashWasEmptied()
    {
        string data = DataDir();
        ModManager manager = Manager(data);
        var (mod, _) = manager.ImportPackage(Package("undo-empty", null, ("a.txt", "payload")));

        manager.Remove(mod);
        manager.EmptyTrash();

        UndoOutcome outcome = manager.UndoLast();
        Assert.False(outcome.Success);
        Assert.DoesNotContain(manager.ListMods(), m => m.Id == mod.Id);
    }

    [Fact]
    public void BaselinesAreKeptPerTarget()
    {
        string data = DataDir();
        var store = BaselineStore.ForDataDirectory(data);
        string target1 = TargetDir();
        string target2 = TargetDir();
        var mod = new ModRecord { Id = "m1", Name = "M", Package = "m.zip" };
        mod.InstalledFiles.Add(new InstalledFile { Destination = "a.txt", InstalledHash = "hash-one" });

        store.Capture(mod, target1);
        mod.InstalledFiles[0].InstalledHash = "hash-two";
        store.Capture(mod, target2);

        Assert.Equal("hash-one", store.Find("m1", target1)!.Files[0].DeployedHash);
        Assert.Equal("hash-two", store.Find("m1", target2)!.Files[0].DeployedHash);
        Assert.Null(store.Find("m1", TargetDir()));
    }

    // ------------------------------------------------------ clear history
    [Fact]
    public void ClearHistoryMovesArchivesToTrashAndUndoRestoresThem()
    {
        string data = DataDir();
        ModManager manager = Manager(data);
        string target = TargetDir();
        var (mod, _) = manager.ImportPackage(Package("h", null, ("a.txt", "payload")));
        manager.Install(mod, target); // creates a history entry + archive infra
        manager.Uninstall(mod, target);

        int before = manager.History.Current.Entries.Count;
        Assert.True(before > 0);

        manager.ClearHistory();
        Assert.Empty(manager.History.Current.Entries);
        Assert.Equal(UndoKinds.ClearHistory, manager.UndoKind);

        UndoOutcome outcome = manager.UndoLast();
        Assert.True(outcome.Success, outcome.Message);
        Assert.Equal(UndoKinds.ClearHistory, outcome.Kind);
        Assert.Equal(before, manager.History.Current.Entries.Count);
    }

    // ------------------------------------------------------- deploy/unload

    [Fact]
    public void UndoDeployUnloadsAndUndoUnloadRedeploys()
    {
        string data = DataDir();
        ModManager manager = Manager(data);
        string target = TargetDir();
        var (mod, _) = manager.ImportPackage(Package("deploy-undo", null, ("a.txt", "payload")));

        manager.Install(mod, target);
        Assert.True(File.Exists(Path.Combine(target, "a.txt")));
        Assert.Equal(UndoKinds.Deploy, manager.UndoKind);

        // Undo deploy -> unload.
        Assert.True(manager.UndoLast().Success);
        Assert.False(manager.ListMods().Single(m => m.Id == mod.Id).Installed);
        Assert.False(File.Exists(Path.Combine(target, "a.txt")));

        // Deploy again, then unload, then undo unload.
        manager.Install(mod, target);
        manager.Uninstall(mod, target);
        Assert.False(File.Exists(Path.Combine(target, "a.txt")));
        Assert.Equal(UndoKinds.Unload, manager.UndoKind);

        Assert.True(manager.UndoLast().Success);
        Assert.True(manager.ListMods().Single(m => m.Id == mod.Id).Installed);
        Assert.Equal("payload", File.ReadAllText(Path.Combine(target, "a.txt")));
    }

    // -------------------------------------------------------------- repair

    [Fact]
    public void UndoRepairRestoresDamagedBytesAndHash()
    {
        string data = DataDir();
        ModManager manager = Manager(data);
        string target = TargetDir();
        var (mod, _) = manager.ImportPackage(Package("repair", null, ("a.txt", "good")));
        manager.Install(mod, target);

        string dest = Path.Combine(target, "a.txt");
        string deployedHash = mod.InstalledFiles.Single().InstalledHash;
        File.WriteAllText(dest, "corrupted");

        int repaired = manager.Repair(mod, target);
        Assert.Equal(1, repaired);
        Assert.Equal("good", File.ReadAllText(dest));
        Assert.Equal(UndoKinds.Repair, manager.UndoKind);

        UndoOutcome outcome = manager.UndoLast();
        Assert.True(outcome.Success, outcome.Message);
        Assert.Equal(UndoKinds.Repair, outcome.Kind);
        Assert.Equal("corrupted", File.ReadAllText(dest)); // damaged bytes restored
        Assert.Equal(deployedHash, mod.InstalledFiles.Single().InstalledHash, ignoreCase: true);
    }

    // -------------------------------------------------------------- compact

    [Fact]
    public void UndoCompactRestoresIndependentDuplicate()
    {
        if (!LibraryCompactor.PlatformSupported)
        {
            return;
        }

        string data = DataDir();
        ModManager manager = Manager(data);
        string pkg = Package("dup", null, ("a.txt", "same"));
        manager.ImportPackage(pkg);
        // Re-import identical bytes under a different file name.
        string pkg2 = Path.Combine(_root, "dup2.zip");
        File.Copy(pkg, pkg2);
        manager.ImportPackage(pkg2);

        var duplicate = manager.ListMods().First(m => m.Package.Contains("dup2", StringComparison.Ordinal));
        string duplicatePath = Path.Combine(manager.ModsDir, duplicate.Package);

        PackageCompactResult result = manager.CompactPackageDuplicates();
        Assert.True(result.Linked >= 1, string.Join("; ", result.Errors));
        Assert.Equal(UndoKinds.Compact, manager.UndoKind);

        // Editing one linked archive edits its twin (hard link). Undo restores independence.
        UndoOutcome outcome = manager.UndoLast();
        Assert.True(outcome.Success, outcome.Message);
        Assert.Equal(UndoKinds.Compact, outcome.Kind);
        Assert.True(File.Exists(duplicatePath));
        Assert.Equal("same", ReadSingleEntry(duplicatePath, "a.txt"));
    }

    // ------------------------------------------------------------ replace

    [Fact]
    public void UndoReplaceRestoresPreviousPackage()
    {
        string data = DataDir();
        ModManager manager = Manager(data);
        string target = TargetDir();
        var (mod, _) = manager.ImportPackage(Package("old", null, ("a.txt", "old")));
        manager.Install(mod, target);
        Assert.Equal("old", File.ReadAllText(Path.Combine(target, "a.txt")));

        string newPackage = Package("new", null, ("a.txt", "new"));
        ModRecord replacement = manager.ReplacePackage(mod, newPackage, target);
        Assert.Equal("new", File.ReadAllText(Path.Combine(target, "a.txt")));
        Assert.Equal(UndoKinds.Replace, manager.UndoKind);

        UndoOutcome outcome = manager.UndoLast();
        Assert.True(outcome.Success, outcome.Message);
        Assert.Equal(UndoKinds.Replace, outcome.Kind);

        // Old record + archive restored, deployment redeployed, replacement removed.
        Assert.DoesNotContain(manager.ListMods(), m => m.Id == replacement.Id);
        Assert.Equal("old", File.ReadAllText(Path.Combine(target, "a.txt")));
        Assert.Contains(manager.ListMods(), m => m.Id == mod.Id);
    }

    // ------------------------------------------------------------- helpers

    private string DataDir()
    {
        string data = Path.Combine(_root, "data-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(data);
        return data;
    }

    private string TargetDir()
    {
        string target = Path.Combine(_root, "target-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(target);
        return target;
    }

    private ModManager Manager(string data)
    {
        return new ModManager(
            new JsonStore<ModDatabase>(Path.Combine(data, "mods.json")),
            new JsonStore<HistoryDatabase>(Path.Combine(data, "history.json")),
            Path.Combine(_root, "mods-" + Guid.NewGuid().ToString("N")),
            Path.Combine(_root, "backups-" + Guid.NewGuid().ToString("N")));
    }

    private string Package(string stem, string? manifest, params (string Name, string Body)[] files)
    {
        string path = Path.Combine(_root, stem + "-" + Guid.NewGuid().ToString("N") + ".zip");
        using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
        if (manifest is not null)
        {
            using var writer = new StreamWriter(archive.CreateEntry(Packages.ManifestFileName).Open());
            writer.Write(manifest);
        }

        foreach (var (name, body) in files)
        {
            using var writer = new StreamWriter(archive.CreateEntry(name).Open(), new UTF8Encoding(false));
            writer.Write(body);
        }

        return path;
    }

    private static string Sha256(string text)
    {
        byte[] bytes = System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(text));
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }

    private static string ReadSingleEntry(string package, string name)
    {
        using var archive = ZipFile.OpenRead(package);
        var entry = archive.GetEntry(name) ?? throw new InvalidOperationException("missing entry");
        using var reader = new StreamReader(entry.Open());
        return reader.ReadToEnd();
    }
}
