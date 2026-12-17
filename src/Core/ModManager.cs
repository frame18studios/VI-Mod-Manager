using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using ViModManager.Models;

namespace ViModManager.Core;

public sealed class LoadOutcome
{
    public string Status { get; init; } = "loaded";
    public string? ConfigPath { get; init; }
}

/// <summary>Outcome of applying a profile and reconciling the deployed set to it.</summary>
public sealed class ProfileSwitchResult
{
    public int ConfigsApplied { get; set; }
    public List<string> Unloaded { get; } = new();
    public List<string> Deployed { get; } = new();
    public List<string> Unchanged { get; } = new();
    public List<(string Name, string Why)> Skipped { get; } = new();
    public List<(string Name, string Why)> Failed { get; } = new();
}

/// <summary>
/// The desired-state difference for a profile switch, computed before anything changes. It is a
/// package-level diff (unload/deploy/unchanged), not a hard-link flip.
/// </summary>
public sealed record ProfileSwitchPlan(
    IReadOnlyList<ModRecord> ToUnload,
    IReadOnlyList<ModRecord> ToDeploy,
    IReadOnlyList<ModRecord> Unchanged,
    IReadOnlyList<(string Name, string Why)> Skipped);

/// <summary>Bytes one package occupies across the library, the target and the backup store.</summary>
public sealed record ModStorageUsage(
    string Id,
    string Name,
    long ArchiveBytes,
    long DeployedBytes,
    long BackupBytes)
{
    public long TotalBytes => ArchiveBytes + DeployedBytes + BackupBytes;
}

public sealed class LoadSummary
{
    public List<string> Loaded { get; } = new();
    public List<(string Name, string Why)> Skipped { get; } = new();
    public List<(string Name, string Why)> Failed { get; } = new();

    /// <summary>Wall-clock duration of the whole bulk operation.</summary>
    public TimeSpan Duration { get; set; }

    /// <summary>Performance-budget advisories; never changes safety behavior.</summary>
    public List<string> BudgetWarnings { get; } = new();
}

/// <summary>
/// An overlap between two package destinations. IDs are the primary identity so duplicate display
/// names and renames cannot make the UI point at the wrong package; names remain as a readable
/// fallback for records that predate IDs.
/// </summary>
public sealed record Conflict(
    string Destination,
    string First,
    string Second,
    string FirstId = "",
    string SecondId = "",
    string WinnerId = "");

/// <summary>One contested destination and every package that claims it.</summary>
public sealed record ConflictNode(
    string Destination,
    IReadOnlyList<(string Id, string Name)> Claimants,
    string WinnerId,
    string WinnerName,
    bool IsOverridden);

/// <summary>
/// A destination two enabled packages patch without necessarily shipping it. The later package in
/// load order wins a key it also sets; per-file overrides do not apply to patch targets.
/// </summary>
public sealed record PatchConflictNode(
    string Destination,
    IReadOnlyList<(string Id, string Name)> Claimants,
    string WinnerName);

/// <summary>The deployment state immediately before a history-recorded action.</summary>
public sealed record DeploymentSnapshot(
    string ModId,
    bool Installed,
    string? Package,
    string? Hash,
    string? Archive);

public sealed class ModManager
{
    private static readonly JsonSerializerOptions ConfigJson = new() { WriteIndented = true };

    private readonly object _operationGate = new();
    private readonly object _stateGate = new();
    private readonly DeploymentJournalStore _journal;

    /// <summary>While positive, nested operations do not overwrite the one-step undo record.</summary>
    private int _undoSuppression;

    public JsonStore<ModDatabase> Store { get; }
    public JsonStore<HistoryDatabase> History { get; }
    public JsonStore<ProfileDatabase>? Profiles { get; }
    public JsonStore<ScriptSetDatabase> ScriptSetStore { get; }

    /// <summary>Original-target baselines recorded on first deployment, for drift detection.</summary>
    public BaselineStore Baselines { get; }

    /// <summary>Metadata-only pristine snapshots of target folders.</summary>
    public TreeBaselineStore TreeBaselines { get; }

    /// <summary>Local recycle bin for data that would otherwise be deleted.</summary>
    public TrashStore Trash { get; }

    /// <summary>One-step undo for the last reversible action.</summary>
    public UndoStore Undo { get; }

    /// <summary>Per-profile save-folder backups.</summary>
    public SaveGameStore SaveGames { get; }

    public string ModsDir { get; }
    public string BackupsDir { get; }

    /// <summary>The data root directory holding app-data JSON, logs, trash and history.</summary>
    public string DataDir { get; }
    public PackageCache Cache { get; } = new();
    public LibraryCompactor Compactor { get; }

    /// <summary>Where extracted payloads are cached when hard-link deployment is enabled.</summary>
    public string PayloadDir { get; }

    /// <summary>Archives kept aside so a replaced package can still be restored from history.</summary>
    public string HistoryDir { get; }

    /// <summary>
    /// Opt-in: link same-volume payloads from the content-addressed cache instead of copying them.
    /// Any link failure falls back to a plain copy, so this never changes which files deploy.
    /// </summary>
    public bool UseTargetHardLinks { get; set; }

    /// <summary>
    /// Total bytes the restore archives kept under the history folder may occupy. The oldest
    /// entries give up their copy first; they can still restore from a library archive with the
    /// same digest.
    /// </summary>
    public long HistoryArchiveCapBytes { get; set; } = 4L * 1024 * 1024 * 1024;

    /// <summary>
    /// Returns available bytes on the volume that contains a target path. Replaceable in tests so
    /// a full disk can be simulated without filling a real drive.
    /// </summary>
    public Func<string, long> FreeSpaceProbe { get; set; } = DefaultFreeSpaceProbe;

    /// <summary>
    /// Returns executable paths for a pre-deploy process guard. Replaceable in tests; production
    /// uses the local process list and never signals a process.
    /// </summary>
    public Func<IReadOnlyList<string>>? RunningProcessProbe { get; set; }

    /// <summary>Headroom kept free beyond the bytes a deployment expects to consume.</summary>
    public const long FreeSpaceHeadroomBytes = 64L * 1024 * 1024;

    private static long DefaultFreeSpaceProbe(string path)
    {
        try
        {
            string root = Path.GetPathRoot(Path.GetFullPath(path)) ?? path;
            return new DriveInfo(root).AvailableFreeSpace;
        }
        catch (Exception exception) when (exception is ArgumentException or IOException or UnauthorizedAccessException)
        {
            // An unmeasurable volume should not block a deploy by itself; other checks still run.
            return long.MaxValue;
        }
    }

    /// <summary>
    /// Set when a previously interrupted operation could not be resolved automatically. The UI
    /// surfaces this so the user knows why a deployment is being refused.
    /// </summary>
    public string? RecoveryWarning { get; private set; }

    /// <summary>True when an unreadable journal is preserving an unresolved transaction.</summary>
    public bool HasCorruptJournal { get; private set; }

    /// <summary>
    /// How the most recently imported archive reached the library: a delta transfer or a verified
    /// full copy. Null when the last import was a folder or a loose file.
    /// </summary>
    public PackageTransferResult? LastPackageTransfer { get; private set; }

    public string? CorruptJournalPath => HasCorruptJournal ? _journal.FilePath : null;

    public ModManager(
        JsonStore<ModDatabase> store,
        JsonStore<HistoryDatabase> history,
        string modsDir,
        string backupsDir,
        JsonStore<ProfileDatabase>? profiles = null,
        JsonStore<ScriptSetDatabase>? scriptSets = null,
        BaselineStore? baselines = null,
        TrashStore? trash = null,
        UndoStore? undo = null,
        TreeBaselineStore? treeBaselines = null,
        SaveGameStore? saveGames = null)
    {
        Store = store;
        History = history;
        Profiles = profiles;
        string dataDir = Path.GetDirectoryName(Store.FilePath)
            ?? throw new InvalidOperationException("The library database has no parent directory.");
        ScriptSetStore = scriptSets ?? new JsonStore<ScriptSetDatabase>(Path.Combine(dataDir, "script-sets.json"));
        ModsDir = Path.GetFullPath(modsDir);
        BackupsDir = Path.GetFullPath(backupsDir);
        Compactor = new LibraryCompactor(ModsDir);
        Directory.CreateDirectory(ModsDir);
        Directory.CreateDirectory(BackupsDir);
        DataDir = dataDir;
        PayloadDir = Path.Combine(dataDir, "payload");
        HistoryDir = Path.Combine(dataDir, "history");

        Baselines = baselines ?? BaselineStore.ForDataDirectory(dataDir);
        TreeBaselines = treeBaselines ?? TreeBaselineStore.ForDataDirectory(dataDir);
        Trash = trash ?? TrashStore.ForDataDirectory(dataDir);
        Undo = undo ?? UndoStore.ForDataDirectory(dataDir);
        SaveGames = saveGames ?? new SaveGameStore(dataDir);

        _journal = new DeploymentJournalStore(dataDir);
        AppLog.Configure(Path.Combine(dataDir, "logs"));
        RecoverPendingOperation();
    }

    /// <summary>A scope that prevents nested destructive calls from overwriting the undo record.</summary>
    private IDisposable SuppressUndo()
    {
        _undoSuppression++;
        return new UndoSuppressionScope(this);
    }

    private sealed class UndoSuppressionScope : IDisposable
    {
        private readonly ModManager _owner;
        private bool _released;

        public UndoSuppressionScope(ModManager owner) => _owner = owner;

        public void Dispose()
        {
            if (_released)
            {
                return;
            }

            _released = true;
            _owner._undoSuppression--;
        }
    }

    /// <summary>Records one-step undo unless a surrounding operation is managing it.</summary>
    private void RecordUndo(UndoRecord record, bool force = false)
    {
        if (!force && _undoSuppression > 0)
        {
            return;
        }

        record.Time = DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
        string? previousId = Undo.Last?.Id;
        Undo.Record(record);
        Undo.PruneExcept(record.Id);
        if (!string.IsNullOrEmpty(previousId) && previousId != record.Id)
        {
            Undo.DeleteSnapshot(previousId!);
        }
    }

    // --------------------------------------------------------------- coordination
    private IDisposable EnterOperation()
    {
        Monitor.Enter(_operationGate);
        return new OperationScope(_operationGate);
    }

    private sealed class OperationScope : IDisposable
    {
        private readonly object _gate;
        private bool _released;

        public OperationScope(object gate) => _gate = gate;

        public void Dispose()
        {
            if (_released)
            {
                return;
            }

            _released = true;
            Monitor.Exit(_gate);
        }
    }

    private List<ModRecord> SnapshotMods()
    {
        lock (_stateGate)
        {
            return Store.Current.Mods.ToList();
        }
    }

    private void EnsureRecovered()
    {
        if (RecoveryWarning is null)
        {
            return;
        }

        // A retry may succeed after a transient lock or removable-drive problem disappeared.
        RecoverPendingOperation();
        if (RecoveryWarning is not null)
        {
            throw new InvalidOperationException(
                "An interrupted deployment needs attention before new changes can be made: " + RecoveryWarning);
        }
    }

    /// <summary>
    /// Explicit user acknowledgement that a preserved, unreadable journal has been inspected. The
    /// file is removed only after this call; no automatic operation can dismiss the warning.
    /// </summary>
    public void AcknowledgeCorruptJournal()
    {
        using var operation = EnterOperation();
        if (!HasCorruptJournal)
        {
            return;
        }

        JournalReadResult read = _journal.ReadDetailed();
        if (read.Status != JournalReadStatus.Corrupt)
        {
            RecoverPendingOperation();
            return;
        }

        _journal.Delete();
        HasCorruptJournal = false;
        RecoveryWarning = null;
        AppLog.Warn($"Unreadable journal acknowledged and removed: {_journal.FilePath}");
        AddHistory("Recovery acknowledged", "Unreadable transaction record removed");
    }

    /// <summary>
    /// Resolves the single pending journal left by a crash or forced shutdown. Installs that had
    /// not committed are rolled back; uninstalls and config writes are completed because their
    /// intent is already durable. The journal remains in place if recovery cannot finish safely.
    /// </summary>
    private void RecoverPendingOperation()
    {
        JournalReadResult read;
        try
        {
            read = _journal.ReadDetailed();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            RecoveryWarning =
                "The deployment journal is currently locked or unavailable. Close other file tools and restart to finish recovery: "
                + exception.Message;
            AppLog.Error(RecoveryWarning, exception);
            return;
        }

        if (read.Status == JournalReadStatus.Unsupported)
        {
            HasCorruptJournal = false;
            RecoveryWarning =
                $"The transaction record at {_journal.FilePath} belongs to a newer VI Mod Manager data schema and was preserved unchanged. Deployments and unloads are blocked: "
                + read.Error;
            AppLog.Error(RecoveryWarning);
            return;
        }

        if (read.Status == JournalReadStatus.Corrupt)
        {
            HasCorruptJournal = true;
            RecoveryWarning =
                $"The transaction record at {_journal.FilePath} is unreadable and was preserved. An interrupted operation may have changed files already; deployments and unloads are blocked. Review that file and the target folder, then acknowledge the warning to continue: "
                + read.Error;
            AppLog.Error(RecoveryWarning);
            return;
        }

        HasCorruptJournal = false;
        if (read.Status == JournalReadStatus.Missing)
        {
            RecoveryWarning = null;
            return;
        }

        DeploymentJournal journal = read.Journal!;
        try
        {
            switch (journal.Operation)
            {
                case DeploymentJournal.InstallOperation:
                    RecoverInstall(journal);
                    break;
                case DeploymentJournal.UninstallOperation:
                    RecoverUninstall(journal);
                    break;
                case DeploymentJournal.ConfigOperation:
                    RecoverConfig(journal);
                    break;
                default:
                    throw new InvalidOperationException(
                        $"The deployment journal contains an unknown operation: {journal.Operation}");
            }

            _journal.Delete();
            PruneBackupBlobs();
            RecoveryWarning = null;
            if (!string.IsNullOrWhiteSpace(journal.ModName))
            {
                AppLog.Warn(
                    $"Recovered interrupted {journal.Operation} for '{journal.ModName}' ({journal.Steps.Count} file(s)).");
                AddHistory("Recovered", journal.ModName, $"{journal.Operation} · {journal.Steps.Count} file(s)");
            }
        }
        catch (Exception exception)
        {
            RecoveryWarning =
                $"Interrupted {journal.Operation} for '{journal.ModName}' could not be recovered automatically: {exception.Message}";
            AppLog.Error(RecoveryWarning, exception);
        }
    }

    private void RecoverInstall(DeploymentJournal journal)
    {
        if (journal.Phase == DeploymentJournal.CommitPhase)
        {
            ModRecord? mod = Get(journal.ModId);
            if (mod is null)
            {
                throw new InvalidOperationException(
                    "The deployed files were committed, but the package record is missing from the library.");
            }

            foreach (var step in journal.Steps)
            {
                string destination = Paths.ResolveWithin(journal.TargetDir, step.Destination);
                if (!File.Exists(destination))
                {
                    throw new InvalidOperationException(
                        $"The committed deployment is missing {step.Destination}.");
                }

                if (!string.IsNullOrWhiteSpace(step.InstalledHash)
                    && !string.Equals(
                        Hashing.Sha256File(destination),
                        step.InstalledHash,
                        StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidOperationException(
                        $"{step.Destination} changed after the interrupted deployment.");
                }
            }

            mod.Installed = true;
            mod.InstalledFiles = journal.Steps;
            mod.InstallId = journal.InstallId;
            mod.LoadedAt ??= DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
            Store.Save();
            Baselines.Capture(mod, journal.TargetDir);
            return;
        }

        var failures = Rollback(journal.Steps, journal.TargetDir);
        if (failures.Count > 0)
        {
            throw new InvalidOperationException(string.Join(" ", failures));
        }
    }

    private void RecoverUninstall(DeploymentJournal journal)
    {
        if (journal.Phase == DeploymentJournal.PreparePhase)
        {
            // Shadowed steps record paths owned by a later package. They were deliberately not
            // restored and must stay that way during crash recovery as well.
            var active = journal.Steps
                .Where(step => !string.Equals(step.Kind, "shadowed", StringComparison.OrdinalIgnoreCase))
                .ToList();
            var (_, failures) = RestoreUninstallSteps(active, journal.TargetDir, strict: true);
            if (failures.Count > 0)
            {
                throw new InvalidOperationException(string.Join(" ", failures));
            }
        }

        ModRecord? mod = Get(journal.ModId);
        if (mod is null)
        {
            return;
        }

        ApplyRebases(journal.Rebases);
        Baselines.Remove(journal.ModId, journal.TargetDir);
        mod.Installed = false;
        mod.InstalledFiles = new List<InstalledFile>();
        mod.InstallId = null;
        mod.LoadedAt = null;
        Store.Save();
    }

    private void RecoverConfig(DeploymentJournal journal)
    {
        if (journal.Phase == DeploymentJournal.PreparePhase)
        {
            var failures = Rollback(journal.Steps, journal.TargetDir);
            if (failures.Count > 0)
            {
                throw new InvalidOperationException(string.Join(" ", failures));
            }

            return;
        }

        ModRecord? mod = Get(journal.ModId);
        if (mod is null)
        {
            throw new InvalidOperationException(
                "The config file was committed, but the package record is missing from the library.");
        }

        foreach (var step in journal.Steps)
        {
            string destination = Paths.ResolveWithin(journal.TargetDir, step.Destination);
            if (!File.Exists(destination))
            {
                throw new InvalidOperationException(
                    $"The committed config file is missing: {step.Destination}.");
            }

            if (!string.IsNullOrWhiteSpace(step.InstalledHash)
                && !string.Equals(
                    Hashing.Sha256File(destination),
                    step.InstalledHash,
                    StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(
                    $"The committed config file changed after the interrupted write: {step.Destination}.");
            }

            mod.InstalledFiles.RemoveAll(file => file.Destination == step.Destination);
            mod.InstalledFiles.Add(step);
        }

        Store.Save();
    }

    // ------------------------------------------------------------------ library
    public List<ModRecord> ListMods() =>
        SnapshotMods()
            .OrderBy(mod => mod.Priority)
            .ThenBy(mod => mod.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

    public List<ModRecord> LoadOrder() =>
        ListMods().Where(mod => mod.Enabled).ToList();

    public ModRecord? Get(string? id) =>
        id is null ? null : SnapshotMods().FirstOrDefault(mod => mod.Id == id);

    /// <summary>Read-only view of byte-identical package archives in the private library folder.</summary>
    public IReadOnlyList<PackageDuplicateGroup> AnalyzePackageDuplicates() =>
        Compactor.Analyze(SnapshotMods());

    /// <summary>
    /// Explicit opt-in pass that replaces verified duplicate archives with hard links. It never
    /// touches the deployment target or rewrites package records.
    /// </summary>
    public PackageCompactResult CompactPackageDuplicates()
    {
        using var operation = EnterOperation();
        EnsureRecovered();

        var result = Compactor.Compact(SnapshotMods());
        if (result.Linked > 0)
        {
            AppLog.Info($"Deduplicated {result.Linked} package(s); about {result.ReclaimedBytes} byte(s) reclaimed.");
            AddHistory("Storage deduplicated", $"{result.Linked} package(s)",
                $"~{result.ReclaimedBytes:N0} byte(s) reclaimed");

            if (_undoSuppression == 0 && result.Links is { Count: > 0 })
            {
                RecordUndo(new UndoRecord
                {
                    Id = Guid.NewGuid().ToString("N"),
                    Kind = UndoKinds.Compact,
                    Label = $"Deduplicate {result.Linked} package(s)",
                    Detail = $"~{result.ReclaimedBytes:N0} byte(s)",
                    Files = result.Links
                        .Select(link => new UndoFile
                        {
                            Destination = link.DuplicatePath,
                            Snapshot = link.CanonicalPath,
                            Hash = link.Hash,
                        })
                        .ToList(),
                });
            }
        }

        return result;
    }

    /// <summary>Read-only inventory of user-supplied script files in a target folder.</summary>
    public ScriptScanResult ScanScripts(string? folder) => ScriptFiles.Scan(folder);

    /// <summary>Renames one user-supplied script file; no loader, injection or process change.</summary>
    public void SetScriptEnabled(string folder, string relativePath, bool enabled)
    {
        using var operation = EnterOperation();
        EnsureRecovered();

        ScriptFiles.SetEnabled(folder, relativePath, enabled);
        AppLog.Info($"Script {(enabled ? "enabled" : "disabled")}: {relativePath} in {folder}");
        AddHistory(enabled ? "Script enabled" : "Script disabled", relativePath);
    }

    public IReadOnlyList<ScriptSet> ListScriptSets() => ScriptSets.List(ScriptSetStore);

    /// <summary>Saves the current .asi file names; no script bytes are copied.</summary>
    public ScriptSet SaveScriptSet(string name, string folder)
    {
        using var operation = EnterOperation();
        EnsureRecovered();

        ScriptSet set = ScriptSets.Capture(ScriptSetStore, name, folder);
        AppLog.Info($"Script set saved: {set.Name} ({set.Files.Count} file(s)).");
        AddHistory("Script set saved", set.Name, $"{set.Files.Count} script(s)");
        return set;
    }

    /// <summary>Applies a saved set by renaming files only; no loader or process change.</summary>
    public ScriptSetResult ApplyScriptSet(ScriptSet set, string folder)
    {
        using var operation = EnterOperation();
        EnsureRecovered();

        ScriptSetResult result = ScriptSets.Apply(set, folder);
        if (result.Applied > 0)
        {
            AppLog.Info($"Script set applied: {set.Name} ({result.Applied} rename(s)).");
            AddHistory("Script set applied", set.Name,
                $"{result.Applied} renamed, {result.Skipped} skipped");
        }

        return result;
    }

    public void DeleteScriptSet(ScriptSet set)
    {
        using var operation = EnterOperation();
        EnsureRecovered();

        ScriptSet? removed = ScriptSetStore.Current.Sets.FirstOrDefault(saved =>
            string.Equals(saved.Name, set.Name, StringComparison.OrdinalIgnoreCase));
        string removedJson = System.Text.Json.JsonSerializer.Serialize(
            removed ?? set, SafetyJson.Options);

        ScriptSets.Delete(ScriptSetStore, set);
        AppLog.Info($"Script set deleted: {set.Name}.");
        AddHistory("Script set deleted", set.Name);

        if (_undoSuppression == 0)
        {
            RecordUndo(new UndoRecord
            {
                Id = Guid.NewGuid().ToString("N"),
                Kind = UndoKinds.RemoveScriptSet,
                Label = $"Delete script set {set.Name}",
                RestoreModJson = removedJson,
            });
        }
    }

    public (ModRecord Record, PackageContents Info) ImportPackage(
        string packagePath,
        PackageSource? source = null,
        string? previousPackagePath = null)
    {
        using var operation = EnterOperation();
        EnsureRecovered();

        // 7z and RAR cannot be read by the ZIP layer, so they are unpacked once into a temp folder
        // named after the original file, which keeps the chosen mod name.
        if (File.Exists(packagePath)
            && !Packages.IsZip(packagePath)
            && Archives.Detect(packagePath) is ArchiveKind.SevenZip or ArchiveKind.Rar)
        {
            string parent = Path.Combine(Path.GetTempPath(), "vimm-unpack-" + Guid.NewGuid().ToString("N"));
            try
            {
                string folder = Path.Combine(parent, Path.GetFileNameWithoutExtension(packagePath));
                Archives.ExtractTo(packagePath, folder);
                return ImportCore(folder, source, previousPackagePath);
            }
            finally
            {
                TryDeleteDirectory(parent);
            }
        }

        return ImportCore(packagePath, source, previousPackagePath);
    }

    private (ModRecord Record, PackageContents Info) ImportCore(
        string packagePath,
        PackageSource? source,
        string? previousPackagePath = null)
    {
        LastPackageTransfer = null;
        if (string.IsNullOrWhiteSpace(packagePath))
        {
            throw new PackageException("Choose a package file or folder first.");
        }

        bool folder = Directory.Exists(packagePath);
        if (!folder && !File.Exists(packagePath))
        {
            throw new PackageException("Package file or folder not found.");
        }

        // .oiv packages are inert data. Translate the declarative loose adds only; archive,
        // text and script commands are reported, never executed or partially reconstructed.
        OivTranslation? oiv = !folder && OivPackage.IsOiv(packagePath)
            ? OivPackage.Translate(packagePath)
            : null;
        bool zip = !folder && (oiv is not null || Packages.IsZip(packagePath));
        var info = new PackageContents();
        JsonObject? manifest = null;

        if (folder)
        {
            foreach (string relative in Packages.SafeFolderFiles(packagePath))
            {
                info.Entries.Add(relative);
            }

            string? manifestPath = Packages.FindManifestFile(packagePath);
            if (manifestPath is not null)
            {
                if (Paths.IsReparsePoint(manifestPath))
                {
                    throw new PackageException("The package manifest cannot be a symbolic link or junction.");
                }

                manifest = Packages.ReadManifestFile(manifestPath);
                info.Manifest = manifest;
            }
        }
        else if (oiv is not null)
        {
            info = Packages.Inspect(packagePath);
            manifest = info.Manifest;
        }
        else if (zip)
        {
            info = Packages.Inspect(packagePath);
            manifest = info.Manifest;
        }
        else
        {
            string extension = Path.GetExtension(packagePath).ToLowerInvariant();
            if (extension is ".7z" or ".rar")
            {
                throw new PackageException(
                    "That archive could not be read. It may be password-protected, damaged or split across volumes.");
            }

            // A single loose file is a valid one-file package: texture, model, script, archive — anything.
            info.Entries.Add(Path.GetFileName(packagePath));
        }

        // Validate the complete destination plan before the package is copied into the library,
        // so a rejected import cannot leave an orphaned archive or a half-registered record.
        List<PackageFile> plannedFiles;
        if (oiv is not null)
        {
            if (oiv.Files.Count == 0)
            {
                string why = oiv.Refusals.Count == 0
                    ? "No loose add commands were found."
                    : string.Join(" ", oiv.Refusals);
                throw new PackageException(
                    $"This OpenIV package has no loose files that can be imported safely. {why}");
            }

            plannedFiles = oiv.Files;
        }
        else if (manifest is not null)
        {
            plannedFiles = Packages.Files(manifest);
        }
        else if (zip)
        {
            plannedFiles = Packages.AutoFiles(packagePath);
        }
        else if (folder)
        {
            plannedFiles = Packages.AutoFilesFromNames(info.Entries);
        }
        else
        {
            string fileName = Path.GetFileName(packagePath);
            plannedFiles = new List<PackageFile>
            {
                new(Paths.SafeRelative(fileName), Paths.SafeRelative(fileName)),
            };
        }

        string requestedId = Text(manifest?["id"]) ?? "";
        string id = new(requestedId.Where(character => char.IsLetterOrDigit(character) || character is '-' or '_').Take(64).ToArray());
        if (id.Length == 0)
        {
            id = Path.GetFileNameWithoutExtension(packagePath);
            id = new(id.Where(character => char.IsLetterOrDigit(character) || character is '-' or '_').Take(64).ToArray());
        }

        if (id.Length == 0)
        {
            id = Guid.NewGuid().ToString("N")[..12];
        }

        // Resolve collisions before storing anything: overwriting an existing package
        // would silently corrupt the mod that already owns that id.
        var existing = SnapshotMods();
        if (existing.Any(mod => mod.Id == id))
        {
            id = $"{id}-{Guid.NewGuid().ToString("N")[..6]}";
        }

        string destination = Path.Combine(ModsDir, id + ".zip");
        while (File.Exists(destination))
        {
            id = $"{id}-{Guid.NewGuid().ToString("N")[..4]}";
            destination = Path.Combine(ModsDir, id + ".zip");
        }

        if (folder)
        {
            Packages.PackDirectory(packagePath, destination);
        }
        else if (zip)
        {
            LastPackageTransfer = PackageTransfer.Copy(packagePath, destination, previousPackagePath);
        }
        else
        {
            Packages.WrapFile(packagePath, destination);
        }

        string oivNote = oiv is not null && oiv.Refusals.Count > 0
            ? " Skipped unsupported OpenIV commands: " + string.Join(" ", oiv.Refusals.Take(4))
                + (oiv.Refusals.Count > 4 ? $" (+{oiv.Refusals.Count - 4} more)" : "") + "."
            : "";

        List<PackageFile> files = plannedFiles;
        bool autoDeploy = manifest is null && files.Count > 0;
        bool hasFomod = info.Entries.Any(entry =>
            entry.Replace('\\', '/').TrimStart('/')
                .EndsWith("fomod/ModuleConfig.xml", StringComparison.OrdinalIgnoreCase));

        var record = new ModRecord
        {
            Id = id,
            Name = Text(manifest?["name"]) ?? (oiv is { Name.Length: > 0 } ? oiv.Name : null)
                ?? Path.GetFileNameWithoutExtension(packagePath.TrimEnd(Path.DirectorySeparatorChar)),
            Version = Text(manifest?["version"]) ?? (oiv is { Version.Length: > 0 } ? oiv.Version : null) ?? "Unknown",
            Author = Text(manifest?["author"]) ?? (oiv is { Author.Length: > 0 } ? oiv.Author : null) ?? "Unknown",
            Description = Text(manifest?["description"])
                ?? (oiv is { Description.Length: > 0 } ? oiv.Description : null)
                ?? (hasFomod && autoDeploy
                    ? "FOMOD package. Declared file and folder mappings appear as selectable groups; scripts and conditions are not evaluated."
                    : autoDeploy
                        ? "Manifest-free package. Every safe file is deployed to the same relative path in the target folder."
                        : "No description provided."),
            Package = Path.GetFileName(destination),
            Enabled = true,
            Installed = false,
            HasManifest = manifest is not null,
            AutoDeploy = autoDeploy,
            AutoFiles = autoDeploy
                ? files.Select(file => new AutoFile { Source = file.Source, Destination = file.Destination }).ToList()
                : new List<AutoFile>(),
            Kind = ModClassifier.Classify(manifest, info.Entries),
            Requirements = ManifestRequirements.Parse(manifest),
            FileCount = info.Entries.Count,
            Sha256 = Hashing.Sha256File(destination),
            Priority = existing.Count == 0 ? 0 : existing.Max(mod => mod.Priority) + 1,
            SourceUrl = source?.Url is string url && url.Length > 0 ? url : "",
            SourceETag = source?.ETag ?? "",
            SourceLastModified = source?.LastModified ?? "",
            SourceLength = source?.Length,
        };

        if (oivNote.Length > 0)
        {
            record.Description += oivNote;
        }

        lock (_stateGate)
        {
            Store.Current.Mods.Add(record);
            try
            {
                Store.Save();
            }
            catch
            {
                // Do not leave an in-memory record or an orphaned archive behind a failed save.
                Store.Current.Mods.Remove(record);
                Cache.Invalidate(destination);
                TryDelete(destination);
                throw;
            }
        }

        string note = $"{info.Entries.Count} item(s) · {record.Kind}";
        if (record.Requirements.Count > 0)
        {
            note += $" · {record.Requirements.Count} requirement(s), advisory only";
        }

        if (oivNote.Length > 0)
        {
            note += " · inert OIV loose files only";
        }

        AppLog.Info($"Imported '{record.Name}' as {record.Id} ({info.Entries.Count} entries). {note}");
        AddHistory("Imported", record.Name, note);
        return (record, info);
    }

    public void Toggle(ModRecord mod, bool enabled)
    {
        using var operation = EnterOperation();
        mod.Enabled = enabled;
        Store.Save();
        AddHistory(enabled ? "Enabled" : "Disabled", mod.Name);
    }

    public void Rename(ModRecord mod, string name)
    {
        using var operation = EnterOperation();
        name = name.Trim();
        if (name.Length == 0)
        {
            throw new InvalidOperationException("Mod name cannot be empty.");
        }

        mod.Name = name;
        Store.Save();
        AddHistory("Renamed", mod.Name);
    }

    /// <summary>
    /// Saves or clears the HTTPS source link used by explicit update checks. Only an absolute
    /// HTTPS URL is accepted; stale validator headers are dropped when the link changes.
    /// </summary>
    public void SetSourceUrl(ModRecord mod, string url)
    {
        using var operation = EnterOperation();
        url = (url ?? "").Trim();
        if (url.Length > 0
            && (!Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) || uri.Scheme != Uri.UriSchemeHttps))
        {
            throw new InvalidOperationException("Only an absolute https:// source link can be saved.");
        }

        mod.SourceUrl = url;
        mod.SourceETag = "";
        mod.SourceLastModified = "";
        mod.SourceLength = null;
        Store.Save();
        AddHistory(url.Length == 0 ? "Cleared source link" : "Saved source link", mod.Name);
    }

    public bool Move(ModRecord mod, int delta)
    {
        using var operation = EnterOperation();
        var mods = ListMods();
        int index = mods.FindIndex(candidate => candidate.Id == mod.Id);
        if (index < 0)
        {
            throw new InvalidOperationException("Mod not found.");
        }

        int target = index + delta;
        if (target < 0 || target >= mods.Count)
        {
            return false;
        }

        (mods[index], mods[target]) = (mods[target], mods[index]);
        for (int position = 0; position < mods.Count; position++)
        {
            mods[position].Priority = position;
        }

        Store.Save();
        AddHistory("Load order changed", mods[target].Name, $"position {target + 1}");
        return true;
    }

    public bool MoveTo(ModRecord mod, int target)
    {
        using var operation = EnterOperation();
        var mods = ListMods();
        int index = mods.FindIndex(candidate => candidate.Id == mod.Id);
        if (index < 0)
        {
            throw new InvalidOperationException("Mod not found.");
        }

        target = Math.Clamp(target, 0, mods.Count - 1);
        if (target == index)
        {
            return false;
        }

        mods.RemoveAt(index);
        mods.Insert(target, mod);
        for (int position = 0; position < mods.Count; position++)
        {
            mods[position].Priority = position;
        }

        Store.Save();
        AddHistory("Load order changed", mod.Name, $"position {target + 1}");
        return true;
    }

    /// <summary>
    /// Replaces a library package with a newer archive while keeping its load-order position,
    /// enabled state and saved values. A deployed package is unloaded and the replacement deployed
    /// in the same operation; if that deployment fails, the previous package is deployed again.
    /// The replacement is imported normally, so a changed manifest id is given a unique suffix.
    /// </summary>
    public ModRecord ReplacePackage(
        ModRecord existing,
        string newPackagePath,
        string? targetDir = null,
        PackageSource? source = null,
        bool recordHistory = true)
    {
        using var operation = EnterOperation();
        EnsureRecovered();

        if (Get(existing.Id) is null)
        {
            throw new InvalidOperationException("That package is no longer in the library.");
        }

        if (existing.Installed && string.IsNullOrWhiteSpace(targetDir))
        {
            throw new InvalidOperationException(
                "A deployed package needs its target folder before it can be replaced.");
        }

        using var undoSuppression = SuppressUndo();

        // Capture everything needed to reverse this replacement before anything moves.
        string existingJson = System.Text.Json.JsonSerializer.Serialize(existing, SafetyJson.Options);
        string existingPackage = existing.Package;
        string existingId = existing.Id;
        bool existingInstalled = existing.Installed;
        string undoTarget = targetDir is null ? "" : Path.GetFullPath(targetDir);
        var existingOverrides = Store.Current.FileOverrides
            .Where(overrideEntry => overrideEntry.WinnerId == existingId)
            .Select(overrideEntry => new FileOverride
            {
                Destination = overrideEntry.Destination,
                WinnerId = overrideEntry.WinnerId,
            })
            .ToList();

        string previousArchive = Path.Combine(ModsDir, existing.Package);
        var (replacement, _) = ImportPackage(
            newPackagePath,
            source,
            File.Exists(previousArchive) ? previousArchive : null);
        replacement.Priority = existing.Priority;
        replacement.Enabled = existing.Enabled;
        replacement.AutoDeploy = existing.AutoDeploy || replacement.AutoDeploy;
        replacement.Config = new Dictionary<string, string>(existing.Config, StringComparer.Ordinal);
        replacement.SelectedFileGroups = new List<string>(existing.SelectedFileGroups);
        replacement.UseDefaultFileGroups = existing.UseDefaultFileGroups;
        if (replacement.SourceUrl.Length == 0)
        {
            replacement.SourceUrl = existing.SourceUrl;
            replacement.SourceETag = existing.SourceETag;
            replacement.SourceLastModified = existing.SourceLastModified;
            replacement.SourceLength = existing.SourceLength;
        }

        bool wasInstalled = existing.Installed;
        bool incremental = wasInstalled
            && existing.InstalledFiles.All(file => file.Kind != "shadowed");
        string root = targetDir is null ? "" : Path.GetFullPath(targetDir);

        // Preflight before anything is unloaded, so a blocked replacement leaves the current
        // deployment exactly as it was. The same plan is handed to Install so unchanged payloads
        // are hashed once, not once here and again at write time.
        DeploymentPlan? preflight = null;
        if (wasInstalled)
        {
            preflight = PlanForReplacement(replacement, root, existing.Id, incremental ? existing : null);
            if (preflight.IntegrityError is not null)
            {
                string integrity = preflight.IntegrityError;
                Remove(replacement);
                throw new InvalidOperationException(integrity);
            }

            if (!preflight.CanDeploy)
            {
                string blockers = string.Join(" ", preflight.Blockers);
                Remove(replacement);
                throw new PackageException(blockers);
            }
        }

        if (wasInstalled && !incremental)
        {
            // Files owned by another package cannot be reused safely, so fall back to a clean swap.
            Uninstall(existing, root);
        }

        try
        {
            if (wasInstalled)
            {
                DeployForReplacement(replacement, root, incremental ? existing : null, preflight);
                if (incremental)
                {
                    RemoveUnclaimedFiles(existing, root, replacement.InstalledFiles);
                }
            }
        }
        catch
        {
            try
            {
                if (replacement.Installed)
                {
                    Uninstall(replacement, root);
                }

                if (wasInstalled)
                {
                    if (incremental && existing.Installed)
                    {
                        // Rollback has already restored the originals, so unload tolerates that state
                        // and a clean redeploy restores payloads, patches and config exactly.
                        Uninstall(existing, root);
                    }

                    DeployForReplacement(existing, root);
                }
            }
            catch (Exception restore)
            {
                AppLog.Error(
                    $"Replacing '{existing.Name}' failed and the previous deployment could not be restored.",
                    restore);
                RecoveryWarning =
                    "The replacement failed and the previous package could not be redeployed. Deploy it again from the library.";
            }

            throw;
        }

        if (incremental)
        {
            // The old record only existed to supply the reused backups and its old-only files.
            existing.Installed = false;
            existing.InstalledFiles = new List<InstalledFile>();
            existing.InstallId = null;
            existing.LoadedAt = null;
        }

        // Keep the outgoing archive before the record is removed, so this entry can restore it.
        string archived = wasInstalled
            ? PreserveHistoryArchive(Path.Combine(ModsDir, existing.Package))
            : "";
        Remove(existing);
        AppLog.Info($"Replaced '{existing.Name}' with '{replacement.Name}'.");
        if (recordHistory)
        {
            AddHistory(
                "Updated",
                replacement.Name,
                $"replaced {existing.Name}",
                new DeploymentSnapshot(
                    replacement.Id,
                    wasInstalled,
                    existing.Package,
                    existing.Sha256,
                    archived));
        }

        // One-step undo for the whole replacement, independent of the nested removes/installs.
        // Only when not itself nested inside another operation that owns the undo record.
        RecordUndo(new UndoRecord
        {
            Id = Guid.NewGuid().ToString("N"),
            Kind = UndoKinds.Replace,
            Label = $"Replace {existing.Name}",
            Detail = $"replaced with {replacement.Name}",
            ModId = existingId,
            TargetDir = undoTarget,
            ReplacementId = replacement.Id,
            WasInstalled = existingInstalled,
            RestoreModJson = existingJson,
            RestoreOverridesJson = System.Text.Json.JsonSerializer.Serialize(existingOverrides, SafetyJson.Options),
            RestoreArchive = archived,
            OriginalPackage = existingPackage,
        }, force: _undoSuppression <= 1);

        return replacement;
    }

    /// <summary>
    /// Restores the deployment recorded by a history entry. A deploy entry returns the package to
    /// "not loaded"; an unload or replacement entry redeploys the version the entry recorded, from
    /// the library archive or the copy kept for it under the history folder.
    /// </summary>
    public int RestoreHistory(HistoryEntry entry, string targetDir)
    {
        using var operation = EnterOperation();
        EnsureRecovered();
        // A restore is not itself a listed one-step-undo target; don't let nested
        // uninstall/replace records clobber the current undo slot.
        using var undoSuppression = SuppressUndo();

        if (!entry.CanRestore)
        {
            throw new InvalidOperationException("This entry does not record a restorable deployment.");
        }

        ModRecord mod = Get(entry.ModId)
            ?? throw new InvalidOperationException(
                "The package from this entry is no longer in the library.");
        string root = Path.GetFullPath(targetDir);

        if (!entry.PreviousInstalled)
        {
            if (mod.Installed)
            {
                Uninstall(mod, root);
            }

            AddHistory("Restored", mod.Name, "not loaded");
            return 0;
        }

        string archive = PreviousArchivePath(entry)
            ?? throw new PackageException(
                "The previous package archive is no longer available. Re-import that version to restore it.");
        if (string.Equals(mod.Sha256, entry.PreviousHash, StringComparison.OrdinalIgnoreCase)
            && File.Exists(Path.Combine(ModsDir, mod.Package)))
        {
            if (mod.Installed)
            {
                Uninstall(mod, root);
            }

            int redeployed = Install(mod, root);
            AddHistory("Restored", mod.Name, $"{redeployed} file(s)");
            return redeployed;
        }

        ModRecord restored = ReplacePackage(mod, archive, targetDir, recordHistory: false);
        AddHistory("Restored", restored.Name, $"{restored.InstalledFiles.Count} file(s)");
        return restored.InstalledFiles.Count;
    }

    public Task<int> RestoreHistoryAsync(HistoryEntry entry, string targetDir) =>
        Task.Run(() => RestoreHistory(entry, targetDir));

    /// <summary>
    /// Moves a package archive out of the library before the outgoing record is removed, so the
    /// recorded history entry can redeploy it later.
    /// </summary>
    private string PreserveHistoryArchive(string archive)
    {
        if (!File.Exists(archive))
        {
            return "";
        }

        string name = Guid.NewGuid().ToString("N") + Path.GetExtension(archive);
        try
        {
            Directory.CreateDirectory(HistoryDir);
            File.Move(archive, Path.Combine(HistoryDir, name));
            return name;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn($"The previous package archive could not be kept for restore: {exception.Message}");
            return "";
        }
    }

    private void TryDeleteHistoryArchive(string? archive)
    {
        if (string.IsNullOrWhiteSpace(archive))
        {
            return;
        }

        try
        {
            string path = Paths.ResolveWithin(HistoryDir, archive);
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or PackageException)
        {
            AppLog.Warn($"A history archive could not be removed: {exception.Message}");
        }
    }

    /// <summary>
    /// Keeps the total size of the restore archives under the cap by deleting the oldest entries'
    /// copies first. The entries themselves remain; only their kept archive is dropped, so a
    /// package still in the library can still be redeployed from it.
    /// </summary>
    private void TrimHistoryArchives()
    {
        var entries = History.Current.Entries;
        var referenced = new List<(int Index, string Path, long Size)>();
        long total = 0;
        for (int index = entries.Count - 1; index >= 0; index--)
        {
            string? archive = entries[index].PreviousArchive;
            if (string.IsNullOrWhiteSpace(archive))
            {
                continue;
            }

            try
            {
                string path = Paths.ResolveWithin(HistoryDir, archive);
                if (!File.Exists(path))
                {
                    // A missing copy keeps its name; restore falls back to the library archive.
                    continue;
                }

                long size = new FileInfo(path).Length;
                referenced.Add((index, path, size));
                total += size;
            }
            catch (Exception exception) when (
                exception is PackageException or IOException or UnauthorizedAccessException)
            {
                // An unreadable entry is skipped rather than failing the whole trim.
            }
        }

        // Oldest entry first. Only archives the log references are considered, so a copy kept for
        // an entry that is about to be written is never mistaken for an orphan.
        foreach (var item in referenced)
        {
            if (total <= HistoryArchiveCapBytes)
            {
                break;
            }

            TryDeleteHistoryArchive(entries[item.Index].PreviousArchive);
            if (File.Exists(item.Path))
            {
                continue;
            }

            total -= item.Size;
            entries[item.Index].PreviousArchive = null;
        }
    }

    private string? PreviousArchivePath(HistoryEntry entry)
    {
        if (!string.IsNullOrWhiteSpace(entry.PreviousArchive))
        {
            string kept = Paths.ResolveWithin(HistoryDir, entry.PreviousArchive);
            if (File.Exists(kept))
            {
                return kept;
            }
        }

        if (string.IsNullOrWhiteSpace(entry.PreviousPackage))
        {
            return null;
        }

        string package = Path.Combine(ModsDir, entry.PreviousPackage);
        return File.Exists(package) ? package : null;
    }

    /// <summary>Removes files the previous version deployed that the replacement does not claim.</summary>
    private void RemoveUnclaimedFiles(ModRecord previous, string root, IReadOnlyList<InstalledFile> claimed)
    {
        var destinations = claimed
            .Select(file => file.Destination)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var steps = previous.InstalledFiles
            .Where(file => !destinations.Contains(file.Destination))
            .Select(CloneStep)
            .ToList();
        if (steps.Count == 0)
        {
            return;
        }

        var (_, failures) = RestoreUninstallSteps(steps, root, strict: true);
        if (failures.Count > 0)
        {
            throw new InvalidOperationException(
                "The previous version's unused files could not be restored: " + string.Join(" ", failures));
        }

        PruneBackupBlobs();
    }

    /// <summary>
    /// Deploys a record that may be disabled, restoring the flag afterwards. A replacement keeps
    /// the previous enabled state, which must not prevent the deployment itself.
    /// </summary>
    private void DeployForReplacement(
        ModRecord mod,
        string targetDir,
        ModRecord? reuse = null,
        DeploymentPlan? plan = null)
    {
        bool enabled = mod.Enabled;
        mod.Enabled = true;
        try
        {
            InstallCore(mod, targetDir, reuse, plan);
        }
        finally
        {
            mod.Enabled = enabled;
        }
    }

    /// <summary>Plans a replacement with the package temporarily treated as deployable.</summary>
    private DeploymentPlan PlanForReplacement(
        ModRecord replacement,
        string targetDir,
        string ignoreOwnerId,
        ModRecord? reuse)
    {
        bool enabled = replacement.Enabled;
        replacement.Enabled = true;
        try
        {
            return BuildPlan(replacement, targetDir, ignoreOwnerId, reuse);
        }
        finally
        {
            replacement.Enabled = enabled;
        }
    }

    public void Remove(ModRecord mod)
    {
        using var operation = EnterOperation();
        EnsureRecovered();

        if (mod.Installed)
        {
            throw new InvalidOperationException("Unload this mod before removing it from the library.");
        }

        string package = Path.Combine(ModsDir, mod.Package);

        // Keep a full copy of what is removed so one-step undo can restore it. Prefer trash over
        // deletion so even "empty trash" is a separate, explicit step.
        string modJson = System.Text.Json.JsonSerializer.Serialize(mod, SafetyJson.Options);
        string? trashedId = null;
        var removedOverrides = new List<FileOverride>();

        // Capture which overrides pointed at this package before dropping them.
        lock (_stateGate)
        {
            removedOverrides = Store.Current.FileOverrides
                .Where(overrideEntry => overrideEntry.WinnerId == mod.Id)
                .Select(overrideEntry => new FileOverride
                {
                    Destination = overrideEntry.Destination,
                    WinnerId = overrideEntry.WinnerId,
                })
                .ToList();
        }

        // Move the archive aside first so restoring the record can also restore its bytes.
        if (File.Exists(package))
        {
            try
            {
                TrashEntry trashed = Trash.MoveFile("package", $"Removed {mod.Name}", package, package);
                trashedId = trashed.Id;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                AppLog.Warn($"Could not move package archive '{package}' to trash: {exception.Message}");
            }
        }

        lock (_stateGate)
        {
            Store.Current.Mods.RemoveAll(candidate => candidate.Id == mod.Id);
            Store.Current.FileOverrides.RemoveAll(overrideEntry => overrideEntry.WinnerId == mod.Id);
            Store.Save();
        }

        Cache.Invalidate(package);
        Baselines.Remove(mod.Id);

        if (_undoSuppression == 0)
        {
            RecordUndo(new UndoRecord
            {
                Id = Guid.NewGuid().ToString("N"),
                Kind = UndoKinds.Remove,
                Label = $"Remove {mod.Name}",
                Detail = $"'{mod.Name}' moved to trash",
                ModId = mod.Id,
                RestoreModJson = modJson,
                RestoreOverridesJson = System.Text.Json.JsonSerializer.Serialize(removedOverrides, SafetyJson.Options),
                TrashIds = trashedId is null ? new List<string>() : new List<string> { trashedId },
            });
        }

        AppLog.Info($"Removed '{mod.Name}' from the library.");
        AddHistory("Removed", mod.Name);
    }

    public List<Conflict> Conflicts()
    {
        var owners = new Dictionary<string, (string Name, string Id)>(StringComparer.OrdinalIgnoreCase);
        var conflicts = new List<Conflict>();
        foreach (var mod in SnapshotMods().Where(mod => mod.Enabled && (mod.HasManifest || mod.AutoDeploy)))
        {
            // Conflicts inspect the package's full claim set: a per-file override still leaves an
            // overlap in the tree, it just changes who wins it.
            List<PackageFile> files;
            try
            {
                files = FilesFor(mod, honorOverrides: false);
            }
            catch (PackageException)
            {
                // A damaged or manually edited package cannot claim destinations.
                continue;
            }

            foreach (var file in files)
            {
                if (owners.TryGetValue(file.Destination, out var owner))
                {
                    conflicts.Add(new Conflict(
                        file.Destination,
                        owner.Name,
                        mod.Name,
                        owner.Id,
                        mod.Id,
                        FileOverrideFor(file.Destination) ?? ""));
                }
                else
                {
                    owners[file.Destination] = (mod.Name, mod.Id);
                }
            }
        }

        return conflicts;
    }

    /// <summary>
    /// Groups every contested destination with all claimants and its active winner. This is the
    /// read-only model behind the per-file override tree; it never changes the target folder.
    /// </summary>
    public IReadOnlyList<ConflictNode> ConflictTree()
    {
        var claims = new Dictionary<string, List<(string Id, string Name, int Priority)>>(
            StringComparer.OrdinalIgnoreCase);
        foreach (var mod in SnapshotMods().Where(mod => mod.Enabled && (mod.HasManifest || mod.AutoDeploy)))
        {
            List<PackageFile> files;
            try
            {
                files = FilesFor(mod, honorOverrides: false);
            }
            catch (PackageException)
            {
                continue;
            }

            foreach (var file in files)
            {
                if (!claims.TryGetValue(file.Destination, out var list))
                {
                    list = new List<(string, string, int)>();
                    claims[file.Destination] = list;
                }

                if (!list.Any(claim => claim.Id == mod.Id))
                {
                    list.Add((mod.Id, mod.Name, mod.Priority));
                }
            }
        }

        var result = new List<ConflictNode>();
        foreach (var (destination, list) in claims)
        {
            if (list.Count < 2)
            {
                continue;
            }

            string? overrideId = FileOverrideFor(destination);
            var claimants = list.Select(claim => (claim.Id, claim.Name)).ToList();
            var winner = overrideId is not null && list.Any(claim => claim.Id == overrideId)
                ? list.First(claim => claim.Id == overrideId)
                : list.OrderByDescending(claim => claim.Priority)
                    .ThenByDescending(claim => claim.Name, StringComparer.OrdinalIgnoreCase)
                    .First();
            result.Add(new ConflictNode(
                destination,
                claimants,
                winner.Id,
                winner.Name,
                overrideId is not null && overrideId == winner.Id));
        }

        return result.OrderBy(node => node.Destination, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>
    /// Groups destinations that two enabled packages patch. This is separate from
    /// <see cref="ConflictTree"/> because a per-file override cannot stop a patch from applying.
    /// </summary>
    public IReadOnlyList<PatchConflictNode> PatchConflicts()
    {
        var claims = new Dictionary<string, List<(string Id, string Name, int Priority)>>(
            StringComparer.OrdinalIgnoreCase);
        foreach (ModRecord mod in SnapshotMods().Where(mod => mod.Enabled))
        {
            IReadOnlyList<TextPatch> patches;
            try
            {
                patches = TextPatches.Parse(ManifestFor(mod));
            }
            catch (PackageException)
            {
                continue;
            }

            foreach (TextPatch patch in patches)
            {
                if (!claims.TryGetValue(patch.File, out var list))
                {
                    list = new List<(string, string, int)>();
                    claims[patch.File] = list;
                }

                if (!list.Any(claim => claim.Id == mod.Id))
                {
                    list.Add((mod.Id, mod.Name, mod.Priority));
                }
            }
        }

        return claims
            .Where(pair => pair.Value.Count > 1)
            .Select(pair => new PatchConflictNode(
                pair.Key,
                pair.Value.Select(claim => (claim.Id, claim.Name)).ToList(),
                pair.Value.OrderByDescending(claim => claim.Priority)
                    .ThenByDescending(claim => claim.Name, StringComparer.OrdinalIgnoreCase)
                    .First().Name))
            .OrderBy(node => node.Destination, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    // ------------------------------------------------------------------ packages
    public JsonObject? ManifestFor(ModRecord mod)
    {
        string package = Path.Combine(ModsDir, mod.Package);
        if (!File.Exists(package))
        {
            return null;
        }

        return Cache.Manifest(package);
    }

    public List<ConfigField> SchemaFor(ModRecord mod)
    {
        string package = Path.Combine(ModsDir, mod.Package);
        return File.Exists(package) ? Cache.Schema(package) : new List<ConfigField>();
    }

    /// <summary>Manifest mappings, chosen variants, and active per-file assignments.</summary>
    public List<PackageFile> FilesFor(ModRecord mod, bool honorOverrides = true)
    {
        var manifest = ManifestFor(mod);
        string package = Path.Combine(ModsDir, mod.Package);
        List<PackageFile> files;
        if (manifest is not null)
        {
            files = ConditionalFiles.Files(
                manifest,
                mod.UseDefaultFileGroups ? null : mod.SelectedFileGroups);
        }
        else
        {
            if (!mod.AutoDeploy)
            {
                return new List<PackageFile>();
            }

            FomodChoicePlan plan = Cache.FomodPlan(package);
            if (plan.HasDeclarations)
            {
                files = FomodChoices.Files(
                    plan,
                    mod.UseDefaultFileGroups ? null : mod.SelectedFileGroups);
            }
            else
            {
                files = new List<PackageFile>();
                foreach (var file in mod.AutoFiles)
                {
                    files.Add(new PackageFile(Paths.SafeRelative(file.Source), Paths.SafeRelative(file.Destination)));
                }

                Packages.ValidateDestinations(files);
            }
        }

        if (!honorOverrides)
        {
            return files;
        }

        return files.Where(file =>
        {
            string? assigned = FileOverrideFor(file.Destination);
            return assigned is null || string.Equals(assigned, mod.Id, StringComparison.Ordinal);
        }).ToList();
    }

    /// <summary>
    /// Optional file groups from the package manifest, or, for a manifest-free package with a
    /// FOMOD, the groups derived from its explicit file and folder declarations.
    /// </summary>
    public IReadOnlyList<FileGroup> GroupsFor(ModRecord mod)
    {
        JsonObject? manifest = ManifestFor(mod);
        return manifest is not null
            ? ConditionalFiles.Parse(manifest)
            : Cache.FomodPlan(Path.Combine(ModsDir, mod.Package)).Groups;
    }

    /// <summary>A read-only view of a FOMOD wizard, if the package happens to include one.</summary>
    public FomodModule? FomodFor(ModRecord mod) =>
        Cache.Fomod(Path.Combine(ModsDir, mod.Package));

    /// <summary>Declarations that were skipped while deriving FOMOD file groups.</summary>
    public IReadOnlyList<string> FomodNotesFor(ModRecord mod)
    {
        if (ManifestFor(mod) is not null)
        {
            return Array.Empty<string>();
        }

        return Cache.FomodPlan(Path.Combine(ModsDir, mod.Package)).Notes;
    }

    /// <summary>Stores chosen variant ids after dropping ids the manifest no longer has.</summary>
    public void SelectFileGroups(ModRecord mod, IReadOnlyCollection<string> ids)
    {
        var known = GroupsFor(mod).Select(group => group.Id)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var selected = ids.Where(id => known.Contains(id))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(id => id, StringComparer.OrdinalIgnoreCase)
            .ToList();

        lock (_stateGate)
        {
            mod.SelectedFileGroups = selected;
            mod.UseDefaultFileGroups = false;
            Store.Save();
        }
    }

    /// <summary>Assigns one contested destination to a specific package, bypassing load order.</summary>
    public void SetFileOverride(string destination, string winnerId)
    {
        string safe = Paths.SafeRelative(destination);
        if (string.IsNullOrWhiteSpace(winnerId))
        {
            throw new PackageException("Choose a package to win this file.");
        }

        lock (_stateGate)
        {
            var mod = Store.Current.Mods.FirstOrDefault(candidate =>
                string.Equals(candidate.Id, winnerId, StringComparison.Ordinal));
            if (mod is null)
            {
                throw new PackageException("That package is no longer in the library.");
            }

            if (!FilesFor(mod, honorOverrides: false).Any(file =>
                    string.Equals(file.Destination, safe, StringComparison.OrdinalIgnoreCase)))
            {
                throw new PackageException("That package does not deploy this destination.");
            }

            Store.Current.FileOverrides.RemoveAll(existing =>
                string.Equals(existing.Destination, safe, StringComparison.OrdinalIgnoreCase));
            Store.Current.FileOverrides.Add(new FileOverride { Destination = safe, WinnerId = winnerId });
            Store.Save();
        }
    }

    /// <summary>Returns a contested destination to automatic load-order resolution.</summary>
    public void ClearFileOverride(string destination)
    {
        string safe = Paths.SafeRelative(destination);
        lock (_stateGate)
        {
            Store.Current.FileOverrides.RemoveAll(existing =>
                string.Equals(existing.Destination, safe, StringComparison.OrdinalIgnoreCase));
            Store.Save();
        }
    }

    private string? FileOverrideFor(string destination) => Store.Current.FileOverrides
        .FirstOrDefault(existing =>
            string.Equals(existing.Destination, destination, StringComparison.OrdinalIgnoreCase))?.WinnerId;

    public string DeployableSummary(ModRecord mod)
    {
        int count;
        try
        {
            count = FilesFor(mod).Count;
        }
        catch (PackageException)
        {
            return "Invalid file mapping";
        }

        if (mod.HasManifest)
        {
            return $"{count} declared file(s)";
        }

        if (!mod.AutoDeploy)
        {
            return "Catalogued only";
        }

        bool fomodDeclarations = Cache.FomodPlan(Path.Combine(ModsDir, mod.Package)).HasDeclarations;
        return fomodDeclarations ? $"{count} FOMOD file(s)" : $"{count} auto-detected file(s)";
    }

    public Dictionary<string, string> ConfigValues(ModRecord mod)
    {
        var schema = SchemaFor(mod);
        var values = ModConfig.Resolve(schema, mod.Config);
        var declared = schema.Select(field => field.Key).ToHashSet(StringComparer.Ordinal);
        foreach (var pair in mod.Config)
        {
            if (!declared.Contains(pair.Key))
            {
                values[pair.Key] = pair.Value ?? "";
            }
        }

        return values;
    }

    public void SaveConfig(ModRecord mod, IReadOnlyDictionary<string, string> values)
    {
        using var operation = EnterOperation();
        var schema = SchemaFor(mod);
        var declared = schema.ToDictionary(field => field.Key, StringComparer.Ordinal);
        var cleaned = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var pair in values)
        {
            string key = pair.Key.Trim();
            if (key.Length == 0 || key.Any(char.IsControl))
            {
                continue;
            }

            cleaned[key] = declared.TryGetValue(key, out ConfigField? field)
                ? ModConfig.Coerce(field, pair.Value)
                : pair.Value ?? "";
        }

        var stored = ModConfig.Resolve(schema, cleaned);
        foreach (var pair in cleaned)
        {
            if (!declared.ContainsKey(pair.Key))
            {
                stored[pair.Key] = pair.Value;
            }
        }

        mod.Config = stored;
        Store.Save();
        AddHistory("Variables saved", mod.Name, $"{stored.Count} variable(s)");
    }

    public void ResetConfig(ModRecord mod)
    {
        using var operation = EnterOperation();
        mod.Config = new Dictionary<string, string>();
        Store.Save();
        AddHistory("Variables reset", mod.Name);
    }

    // ---------------------------------------------------------------- deployment
    /// <summary>
    /// Computes the exact changes a deployment would make without touching the target folder.
    /// Install consumes this same plan, so the dialog and the execution path cannot drift. The UI
    /// may use the cached digest for a preview; the write path always requests a full hash.
    /// </summary>
    public DeploymentPlan BuildPlan(
        ModRecord mod,
        string targetDir,
        string? ignoreOwnerId = null,
        ModRecord? reuse = null)
    {
        var plan = new DeploymentPlan();

        // The same guard used by the Target page runs here too, so a read-only or in-use
        // folder cannot pass the dialog and then fail at the write stage.
        TargetGuardResult guard = TargetGuard.Check(targetDir, RunningProcessProbe?.Invoke());
        if (!guard.Allowed)
        {
            foreach (string line in guard.Message.Split('\n'))
            {
                if (line.Trim().Length > 0)
                {
                    plan.Blockers.Add(line.Trim());
                }
            }

            return plan;
        }

        string root = Path.GetFullPath(targetDir);

        if (mod.Installed)
        {
            plan.Blockers.Add("This package is already deployed. Sync it again to refresh its values.");
        }

        if (!mod.Enabled)
        {
            plan.Blockers.Add("This package is disabled.");
        }

        JsonObject? manifest = ManifestFor(mod);
        foreach (string warning in ManifestRequirements.Warnings(manifest, mod, SnapshotMods()))
        {
            plan.Warnings.Add(warning);
        }

        FomodChoicePlan fomod = manifest is null && mod.AutoDeploy
            ? Cache.FomodPlan(Path.Combine(ModsDir, mod.Package))
            : FomodChoicePlan.Empty;
        List<PackageFile> files;
        try
        {
            if (manifest is null && !mod.AutoDeploy)
            {
                plan.Blockers.Add("This package has no readable manifest and auto-deploy is off.");
            }

            files = FilesFor(mod);
            if (files.Count == 0)
            {
                if (FilesFor(mod, honorOverrides: false).Count == 0)
                {
                    plan.Blockers.Add(fomod.HasChoices
                        ? "No FOMOD option is selected and this package has no base files. Choose an option in the Library."
                        : "This package contains no deployable files.");
                }
                else
                {
                    plan.Warnings.Add(
                        "Every file in this package is assigned to another package by a per-file override; nothing will be deployed.");
                }
            }
        }
        catch (PackageException exception)
        {
            files = new List<PackageFile>();
            plan.Blockers.Add(exception.Message);
        }

        if (fomod.HasDeclarations)
        {
            plan.Warnings.Add(
                "FOMOD mappings use declared file and folder entries only; scripts and dependency conditions are not evaluated.");
        }

        string package = Path.Combine(ModsDir, mod.Package);
        var entries = new Dictionary<string, ZipArchiveEntry>(StringComparer.OrdinalIgnoreCase);
        var previousFiles = ReuseRecords(reuse);
        if (!File.Exists(package))
        {
            plan.Blockers.Add("The package archive is missing from the library folder.");
        }
        else
        {
            if (!string.IsNullOrWhiteSpace(mod.Sha256))
            {
                // The digest is memoized by a size and content-sample fingerprint, so a
                // multi-gigabyte archive is fully read once per real change rather than once per
                // plan and once per deploy. A changed archive gets a new fingerprint, is re-hashed,
                // and fails the comparison below.
                string actual = Cache.Sha256For(package);
                if (!string.Equals(actual, mod.Sha256, StringComparison.OrdinalIgnoreCase))
                {
                    plan.IntegrityError =
                        "The package archive changed after it was imported. Remove and re-import it before deploying.";
                    plan.Blockers.Add(plan.IntegrityError);
                }
            }

            try
            {
                using var archive = Packages.OpenArchive(package);
                foreach (var pair in EntryLookup(archive))
                {
                    entries[pair.Key] = pair.Value;
                }
            }
            catch (PackageException exception)
            {
                plan.Blockers.Add(exception.Message);
            }
        }

        var owners = SnapshotMods()
            .Where(candidate => candidate.Id != mod.Id
                && candidate.Id != ignoreOwnerId
                && candidate.Installed
                && candidate.Enabled)
            .ToList();

        foreach (var file in files)
        {
            entries.TryGetValue(file.Source, out ZipArchiveEntry? sourceEntry);
            long bytes = sourceEntry?.Length ?? 0;
            if (sourceEntry is null)
            {
                plan.Blockers.Add($"Package is missing source file: {file.Source}");
            }

            string destination;
            try
            {
                destination = Paths.ResolveWithin(root, file.Destination);
                _ = Paths.ResolveWithin(BackupsDir, file.Destination);
            }
            catch (PackageException exception)
            {
                plan.Blockers.Add(exception.Message);
                continue;
            }

            if (Directory.Exists(destination))
            {
                plan.Blockers.Add($"{file.Destination}: a directory exists at the destination path.");
            }

            bool exists = File.Exists(destination);
            long backupBytes = 0;
            if (exists)
            {
                try
                {
                    backupBytes = new FileInfo(destination).Length;
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    plan.Blockers.Add($"{file.Destination}: {exception.Message}");
                }
            }

            previousFiles.TryGetValue(file.Destination, out InstalledFile? previous);
            InstalledFile? retained = sourceEntry is not null
                && previous is not null
                && Retainable(previous, sourceEntry, destination)
                ? previous
                : null;
            DeploymentPlanEntry entry;
            if (retained is not null)
            {
                // The bytes are already deployed and unchanged: nothing is extracted or written.
                entry = new DeploymentPlanEntry
                {
                    Source = file.Source,
                    Destination = file.Destination,
                    Action = "keep",
                    ReusePrevious = retained,
                };
            }
            else
            {
                entry = new DeploymentPlanEntry
                {
                    Source = file.Source,
                    Destination = file.Destination,
                    Action = exists ? "replace" : "add",
                    BytesToWrite = bytes,
                    // A replacement carries the earlier deployment's original backup forward.
                    BytesToBackup = previous is null ? backupBytes : 0,
                };
            }

            plan.Entries.Add(entry);

            string? owner = owners
                .Where(candidate => candidate.InstalledFiles.Any(installed =>
                    installed.Destination.Equals(file.Destination, StringComparison.OrdinalIgnoreCase)))
                .OrderByDescending(candidate => candidate.Priority)
                .ThenByDescending(candidate => candidate.Name, StringComparer.OrdinalIgnoreCase)
                .Select(candidate => candidate.Name)
                .FirstOrDefault();
            if (owner is not null)
            {
                entry.ConflictOwner = owner;
                string reason = FileOverrideFor(file.Destination) is not null
                    ? "a per-file override gives this package the path"
                    : "load order gives this package the path";
                plan.Warnings.Add($"{owner} also deploys {file.Destination}; it will be overwritten ({reason}).");
            }
        }

        if (manifest is not null)
        {
            AddPatchPlanEntries(plan, manifest, root, previousFiles);
        }

        // Writes land on the target volume; backups live in the data root and may be on another
        // volume. Probe both so a full backup drive cannot fail an install after the first write.
        long targetAvailable = FreeSpaceProbe(root);
        long backupAvailable = FreeSpaceProbe(BackupsDir);
        long targetRequired = plan.BytesToWrite + FreeSpaceHeadroomBytes;
        long backupRequired = plan.BytesToBackup + FreeSpaceHeadroomBytes;
        plan.FreeSpaceAfter = Math.Min(targetAvailable - targetRequired, backupAvailable - backupRequired);

        if (targetAvailable < targetRequired)
        {
            plan.Blockers.Add(
                $"Not enough free space on the target volume: need {FormatBytes(targetRequired)} " +
                $"({FormatBytes(plan.BytesToWrite)} to write + {FormatBytes(FreeSpaceHeadroomBytes)} headroom), " +
                $"but only {FormatBytes(targetAvailable)} is available.");
        }

        if (backupAvailable < backupRequired)
        {
            plan.Blockers.Add(
                $"Not enough free space on the backup volume: need {FormatBytes(backupRequired)} " +
                $"({FormatBytes(plan.BytesToBackup)} to back up + {FormatBytes(FreeSpaceHeadroomBytes)} headroom), " +
                $"but only {FormatBytes(backupAvailable)} is available.");
        }

        return plan;
    }

    /// <summary>
    /// Adds one plan entry per manifest patch target. The patched text is produced now with the
    /// same code the write path uses, so an unreadable or unparseable target blocks the deploy
    /// before any destination byte changes.
    /// </summary>
    private void AddPatchPlanEntries(
        DeploymentPlan plan,
        JsonObject manifest,
        string root,
        IReadOnlyDictionary<string, InstalledFile> previousFiles)
    {
        IReadOnlyList<TextPatch> patches;
        try
        {
            patches = TextPatches.Parse(manifest);
        }
        catch (PackageException exception)
        {
            patches = Array.Empty<TextPatch>();
            plan.Blockers.Add(exception.Message);
        }

        string? configRelative = ModConfig.ConfigDestination(manifest) is string configPath
            ? Paths.SafeRelative(configPath)
            : null;
        var planned = plan.Entries
            .Select(entry => entry.Destination)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (TextPatch patch in patches)
        {
            string safeRelative = patch.File;
            if (!planned.Add(safeRelative))
            {
                plan.Blockers.Add(
                    $"{safeRelative} is both deployed and patched by this package; remove one declaration.");
                continue;
            }

            if (configRelative is not null
                && string.Equals(configRelative, safeRelative, StringComparison.OrdinalIgnoreCase))
            {
                plan.Blockers.Add(
                    $"{safeRelative} is both the generated config file and a patch target; remove one declaration.");
                continue;
            }

            string destination;
            try
            {
                destination = Paths.ResolveWithin(root, safeRelative);
                _ = Paths.ResolveWithin(BackupsDir, safeRelative);
            }
            catch (PackageException exception)
            {
                plan.Blockers.Add(exception.Message);
                continue;
            }

            if (Directory.Exists(destination))
            {
                plan.Blockers.Add($"{safeRelative}: a directory exists at the patch target.");
                continue;
            }

            bool exists = File.Exists(destination);
            long bytesToBackup = 0;
            string? existingText = null;
            if (exists)
            {
                try
                {
                    bytesToBackup = new FileInfo(destination).Length;
                    if (bytesToBackup > TextPatches.MaxBytes)
                    {
                        plan.Blockers.Add(
                            $"{safeRelative}: the patch target is larger than {TextPatches.MaxBytes} bytes.");
                        continue;
                    }

                    existingText = File.ReadAllText(destination);
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    plan.Blockers.Add($"{safeRelative}: {exception.Message}");
                    continue;
                }
            }

            long bytesToWrite;
            try
            {
                bytesToWrite = Encoding.UTF8.GetByteCount(
                    TextPatches.Apply(safeRelative, existingText, patch));
            }
            catch (PackageException exception)
            {
                plan.Blockers.Add(exception.Message);
                continue;
            }

            plan.Entries.Add(new DeploymentPlanEntry
            {
                Source = "",
                Destination = safeRelative,
                Action = exists ? "replace" : "add",
                BytesToWrite = bytesToWrite,
                // A replacement already owns a backup for this path and carries it forward.
                BytesToBackup = previousFiles.ContainsKey(safeRelative) ? 0 : bytesToBackup,
                IsPatch = true,
            });
        }
    }

    /// <summary>Earlier deployment records by destination, or an empty map for a fresh install.</summary>
    private static Dictionary<string, InstalledFile> ReuseRecords(ModRecord? reuse) =>
        reuse is { Installed: true }
            ? reuse.InstalledFiles
                .Where(file => file.Kind != "shadowed")
                .GroupBy(file => file.Destination, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(group => group.Key, group => group.First(), StringComparer.OrdinalIgnoreCase)
            : new Dictionary<string, InstalledFile>(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// True when a replacement may keep the deployed bytes: the archive entry is identical and the
    /// file on disk still matches the recorded digest. The archive size and CRC settle most files;
    /// the full hash runs only for those that pass.
    /// </summary>
    private static bool Retainable(InstalledFile previous, ZipArchiveEntry entry, string destination)
    {
        if (previous.SourceSize != entry.Length
            || previous.SourceCrc != entry.Crc32
            || previous.InstalledHash.Length == 0
            || !File.Exists(destination))
        {
            return false;
        }

        try
        {
            return new FileInfo(destination).Length == entry.Length
                && string.Equals(
                    Hashing.Sha256File(destination),
                    previous.InstalledHash,
                    StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Plans every enabled package that would be touched by a deploy-all.</summary>
    public List<(ModRecord Mod, DeploymentPlan Plan)> BuildPlanAll(string targetDir)
    {
        var plans = new List<(ModRecord, DeploymentPlan)>();
        foreach (var mod in LoadOrder())
        {
            if (mod.Installed || (!mod.HasManifest && !mod.AutoDeploy))
            {
                // Installed packages only need their values re-synced; there is no file plan.
                continue;
            }

            plans.Add((mod, BuildPlan(mod, targetDir)));
        }

        return plans;
    }

    private static string FormatBytes(long bytes)
    {
        if (bytes >= 1024L * 1024 * 1024)
        {
            return $"{bytes / (1024.0 * 1024 * 1024):0.##} GiB";
        }

        if (bytes >= 1024L * 1024)
        {
            return $"{bytes / (1024.0 * 1024):0.##} MiB";
        }

        if (bytes >= 1024)
        {
            return $"{bytes / 1024.0:0.##} KiB";
        }

        return $"{bytes} B";
    }

    /// <summary>
    /// Resolves the source spellings used by both manifest and auto-deploy packages to real ZIP
    /// entries, including wrapper-stripped and whitespace-trimmed names.
    /// </summary>
    private static Dictionary<string, ZipArchiveEntry> EntryLookup(ZipArchive archive)
    {
        var lookup = new Dictionary<string, ZipArchiveEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in archive.Entries)
        {
            if (entry.Name.Length == 0)
            {
                continue;
            }

            string normalized = entry.FullName.Replace('\\', '/');
            lookup[normalized] = entry;
            lookup[normalized.Trim()] = entry;
        }

        var map = Packages.EntrySourceMap(
            archive.Entries.Select(entry => entry.FullName),
            includeRawSpellings: true);
        foreach (var pair in map)
        {
            string raw = pair.Value.Replace('\\', '/');
            if (lookup.TryGetValue(raw, out ZipArchiveEntry? entry) || lookup.TryGetValue(raw.Trim(), out entry))
            {
                lookup[pair.Key] = entry;
            }
        }

        return lookup;
    }

    /// <summary>
    /// Reports what the library, backup store and payload cache occupy. Read-only and safe to call
    /// while the library is open; unreadable entries are skipped rather than failing the report.
    /// </summary>
    public StorageUsage MeasureStorage()
    {
        using var operation = EnterOperation();
        int packages = SnapshotMods().Count;
        int blobs = 0;
        try
        {
            string blobDir = Path.Combine(BackupsDir, BackupBlobFolder);
            if (Directory.Exists(blobDir))
            {
                blobs = Directory.EnumerateFiles(blobDir, "*", SearchOption.AllDirectories).Count();
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // A partially readable backup folder still reports what it can.
        }

        return new StorageUsage(
            packages,
            blobs,
            DirectoryBytes(ModsDir),
            DirectoryBytes(BackupsDir),
            DirectoryBytes(PayloadDir));
    }

    /// <summary>
    /// Per-package storage across the library archive, deployed source bytes and backup files.
    /// Deployed bytes use the recorded uncompressed source size, so the ledger does not need the
    /// target folder to be present. Read-only.
    /// </summary>
    public IReadOnlyList<ModStorageUsage> MeasureModStorage()
    {
        using var operation = EnterOperation();
        var usage = new List<ModStorageUsage>();

        foreach (ModRecord mod in SnapshotMods())
        {
            long archive = 0;
            try
            {
                string package = Path.Combine(ModsDir, mod.Package);
                if (File.Exists(package))
                {
                    archive = new FileInfo(package).Length;
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // An unreadable archive contributes nothing.
            }

            long deployed = mod.InstalledFiles.Sum(file => Math.Max(0, file.SourceSize));
            long backups = 0;
            foreach (InstalledFile file in mod.InstalledFiles)
            {
                if (string.IsNullOrWhiteSpace(file.Backup))
                {
                    continue;
                }

                try
                {
                    string path = Paths.ResolveWithin(BackupsDir, file.Backup);
                    if (File.Exists(path))
                    {
                        backups += new FileInfo(path).Length;
                    }
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or PackageException)
                {
                    // A missing backup is still a valid ledger entry.
                }
            }

            usage.Add(new ModStorageUsage(mod.Id, mod.Name, archive, deployed, backups));
        }

        return usage.OrderByDescending(item => item.TotalBytes).ToList();
    }

    private static long DirectoryBytes(string directory)
    {
        long total = 0;
        try
        {
            foreach (string file in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories))
            {
                try
                {
                    total += new FileInfo(file).Length;
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    // A vanished or locked file contributes nothing.
                }
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Keep the running total for whatever was readable.
        }

        return total;
    }

    /// <summary>
    /// Compares every deployed file with the bytes its package recorded. Read-only: it writes no
    /// backup, journal entry or library record.
    /// </summary>
    public DeploymentAudit Audit(ModRecord mod, string targetDir)
    {
        using var operation = EnterOperation();
        EnsureRecovered();
        return AuditCore(mod, targetDir);
    }

    private DeploymentAudit AuditCore(ModRecord mod, string targetDir)
    {
        string root = Path.GetFullPath(targetDir);
        if (!Directory.Exists(root))
        {
            throw new InvalidOperationException("Select a valid target folder first.");
        }

        if (!mod.Installed)
        {
            throw new InvalidOperationException("This package is not deployed.");
        }

        _ = PlanShadowRebases(mod, root, out var shadowed);
        var files = new List<InstalledFileStatus>();
        int verified = 0;
        int missing = 0;
        int modified = 0;
        int unreadable = 0;
        int owned = 0;
        foreach (var file in mod.InstalledFiles)
        {
            string state;
            if (shadowed.Contains(file.Destination))
            {
                state = "owned";
                owned++;
            }
            else
            {
                try
                {
                    string destination = Paths.ResolveWithin(root, file.Destination);
                    if (!File.Exists(destination))
                    {
                        state = "missing";
                        missing++;
                    }
                    else if (!string.IsNullOrWhiteSpace(file.InstalledHash)
                        && !string.Equals(
                            Hashing.Sha256File(destination),
                            file.InstalledHash,
                            StringComparison.OrdinalIgnoreCase))
                    {
                        state = "modified";
                        modified++;
                    }
                    else
                    {
                        state = "ok";
                        verified++;
                    }
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    state = "unreadable";
                    unreadable++;
                }
            }

            files.Add(new InstalledFileStatus(file.Destination, state));
        }

        return new DeploymentAudit(verified, missing, modified, unreadable, owned, files);
    }

    /// <summary>
    /// Re-extracts payload files that are missing or no longer match their recorded hash. Each
    /// replacement is staged beside the destination and moved into place, so an interruption can
    /// only leave the old or the new bytes and the pass can be repeated safely. Generated config
    /// files are left to a normal sync, and destinations owned by another package are skipped.
    /// </summary>
    public int Repair(ModRecord mod, string targetDir)
    {
        using var operation = EnterOperation();
        EnsureRecovered();

        string root = Path.GetFullPath(targetDir);
        DeploymentAudit audit = AuditCore(mod, root);
        var damaged = audit.Files
            .Where(file => file.State is "missing" or "modified")
            .Select(file => file.Destination)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (damaged.Count == 0)
        {
            return 0;
        }

        string package = Path.Combine(ModsDir, mod.Package);
        if (!File.Exists(package))
        {
            throw new PackageException(
                "The package archive is missing from the library folder, so these files cannot be repaired.");
        }

        var sources = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in FilesFor(mod, honorOverrides: false))
        {
            sources[file.Destination] = file.Source;
        }

        int repaired = 0;
        var undoFiles = new List<UndoFile>();
        string undoId = Guid.NewGuid().ToString("N");
        string? undoDir = null;
        int snapshotIndex = 0;
        using (var archive = Packages.OpenArchive(package))
        {
            var entries = EntryLookup(archive);
            foreach (var file in mod.InstalledFiles)
            {
                if (!damaged.Contains(file.Destination)
                    || string.Equals(file.Kind, "config", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (!sources.TryGetValue(file.Destination, out string? source)
                    || !entries.TryGetValue(source, out ZipArchiveEntry? entry))
                {
                    continue;
                }

                string destination = Paths.ResolveWithin(root, file.Destination);
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                string temp = StagingPath(root, destination, "repair");
                string priorInstalledHash = file.InstalledHash;
                try
                {
                    destination = Paths.ResolveWithin(root, file.Destination);
                    (_, string hash) = Packages.ExtractEntryToFileAndHash(entry, temp, createNew: true);
                    destination = Paths.ResolveWithin(root, file.Destination);

                    // Snapshot the damaged file before overwriting it so undo can put it back.
                    if (_undoSuppression == 0)
                    {
                        string snapshot;
                        bool existed = File.Exists(destination);
                        if (existed)
                        {
                            undoDir ??= Undo.CreateSnapshotDirectory(undoId);
                            snapshot = Path.Combine(undoDir, snapshotIndex++ + Path.GetExtension(destination));
                            File.Copy(destination, snapshot, true);
                        }
                        else
                        {
                            snapshot = "";
                        }

                        undoFiles.Add(new UndoFile
                        {
                            Destination = destination,
                            Snapshot = snapshot,
                            Existed = existed,
                            PriorInstalledHash = priorInstalledHash,
                        });
                    }

                    File.Move(temp, destination, true);
                    file.InstalledHash = hash;
                    repaired++;
                }
                finally
                {
                    TryDelete(temp);
                }
            }
        }

        if (repaired == 0)
        {
            Undo.DeleteSnapshot(undoId);
            return 0;
        }

        try
        {
            Store.Save();
        }
        catch (Exception exception)
        {
            RecoveryWarning =
                "Files were repaired, but the library record could not be saved. Restart VI Mod Manager to finish recovery.";
            AppLog.Error($"Repair commit failed for '{mod.Name}'.", exception);
            throw new InvalidOperationException(RecoveryWarning, exception);
        }

        AppLog.Info($"Repaired {repaired} file(s) for '{mod.Name}'.");
        AddHistory("Repaired", mod.Name, $"{repaired} file(s) re-extracted");

        // Update baseline deployed hashes to the repaired content.
        Baselines.UpdateDeployedHashes(mod.Id, mod.InstalledFiles, root);

        if (_undoSuppression == 0 && undoFiles.Count > 0)
        {
            RecordUndo(new UndoRecord
            {
                Id = undoId,
                Kind = UndoKinds.Repair,
                Label = $"Repair {mod.Name}",
                Detail = $"{repaired} file(s) re-extracted",
                ModId = mod.Id,
                TargetDir = root,
                Files = undoFiles,
            });
        }
        else
        {
            Undo.DeleteSnapshot(undoId);
        }

        return repaired;
    }

    /// <summary>
    /// Links an extracted payload into the target from the content-addressed cache. Returns false
    /// when the caller should move the staged file into place, so every failure becomes a copy.
    /// </summary>
    private bool TryLinkPayload(string staged, string hash, string destination)
    {
        if (!UseTargetHardLinks || !PayloadLinks.TryCreate(staged, destination))
        {
            return false;
        }

        // The destination link keeps the bytes alive, so the staged name is disposable whether or
        // not the cache accepted a second name for them.
        PromoteToPayloadCache(staged, hash);
        TryDelete(staged);
        return true;
    }

    /// <summary>
    /// Gives a linked payload a second name in the content-addressed cache, so a later install of
    /// the same bytes links instead of extracting again. Best effort: a cache on another volume,
    /// or without permission, simply leaves this install unchanged.
    /// </summary>
    private void PromoteToPayloadCache(string staged, string hash)
    {
        if (hash.Length < 3)
        {
            return;
        }

        try
        {
            string blob = Paths.ResolveWithin(PayloadDir, $"{hash[..2]}/{hash}");
            Directory.CreateDirectory(Path.GetDirectoryName(blob)!);
            if (File.Exists(blob) && new FileInfo(blob).Length == new FileInfo(staged).Length)
            {
                return;
            }

            File.Move(staged, blob, true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn($"Payload cache promotion was skipped for {staged}: {exception.Message}");
        }
    }

    /// <summary>
    /// Deploys a package. When <paramref name="reuse"/> is a currently deployed package, payloads
    /// whose archive entry and deployed bytes are unchanged are kept, including their original
    /// backups, so an update only rewrites what actually changed.
    /// </summary>
    public int Install(ModRecord mod, string targetDir, ModRecord? reuse = null) =>
        InstallCore(mod, targetDir, reuse, null);

    private int InstallCore(ModRecord mod, string targetDir, ModRecord? reuse, DeploymentPlan? preflight)
    {
        using var operation = EnterOperation();
        EnsureRecovered();

        string root = Path.GetFullPath(targetDir);
        if (!Directory.Exists(root))
        {
            throw new InvalidOperationException("Select a valid target folder first.");
        }

        if (mod.Installed)
        {
            throw new InvalidOperationException("This package is already deployed. Sync it again to refresh its values.");
        }

        if (!mod.Enabled)
        {
            throw new InvalidOperationException("This package is disabled.");
        }

        JsonObject? manifest = ManifestFor(mod);
        if (manifest is null && !mod.AutoDeploy)
        {
            throw new InvalidOperationException("This package has no readable manifest and auto-deploy is off.");
        }

        var files = FilesFor(mod);
        if (files.Count == 0 && FilesFor(mod, honorOverrides: false).Count == 0)
        {
            throw new InvalidOperationException("This package contains no deployable files.");
        }

        // The plan is the single preflight gate. It re-checks every condition above plus package
        // integrity, missing sources, path safety and free space before anything is written.
        DeploymentPlan plan = preflight ?? BuildPlan(mod, root, reuse?.Id, reuse);
        if (plan.IntegrityError is not null)
        {
            throw new InvalidOperationException(plan.IntegrityError);
        }

        if (!plan.CanDeploy)
        {
            throw new PackageException(string.Join(" ", plan.Blockers));
        }

        bool incremental = reuse is not null
            && reuse.Installed
            && reuse.InstalledFiles.All(file => file.Kind != "shadowed");
        var previousFiles = incremental
            ? ReuseRecords(reuse)
            : new Dictionary<string, InstalledFile>(StringComparer.OrdinalIgnoreCase);
        var retained = plan.Entries
            .Where(entry => entry.ReusePrevious is not null)
            .ToDictionary(
                entry => entry.Destination,
                entry => entry.ReusePrevious!,
                StringComparer.OrdinalIgnoreCase);
        var reused = new List<InstalledFile>();

        string package = Path.Combine(ModsDir, mod.Package);

        string installId = Guid.NewGuid().ToString("N");
        string backupRoot = Path.Combine(BackupsDir, installId);
        var installed = new List<InstalledFile>();
        var journal = new DeploymentJournal
        {
            Operation = DeploymentJournal.InstallOperation,
            Phase = DeploymentJournal.PreparePhase,
            ModId = mod.Id,
            ModName = mod.Name,
            TargetDir = root,
            InstallId = installId,
            StartedAt = DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
        };

        AppLog.Info($"Deploy started for '{mod.Name}' ({mod.Id}) into {root}.");
        _journal.Write(journal);

        try
        {
            using (var archive = Packages.OpenArchive(package))
            {
                var entries = EntryLookup(archive);

                // Preflight the whole plan before writing anything. A missing source should abort
                // before a single destination has been replaced.
                foreach (var file in files)
                {
                    if (!entries.ContainsKey(file.Source))
                    {
                        throw new PackageException($"Package is missing source file: {file.Source}");
                    }

                    _ = Paths.ResolveWithin(root, file.Destination);
                    _ = Paths.ResolveWithin(backupRoot, file.Destination);
                }

                foreach (var file in files)
                {
                    var entry = entries[file.Source];
                    string destination = Paths.ResolveWithin(root, file.Destination);
                    Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                    previousFiles.TryGetValue(file.Destination, out InstalledFile? previous);

                    // The plan already verified these bytes, so nothing is extracted, backed up
                    // or written for a retained file.
                    if (retained.TryGetValue(file.Destination, out InstalledFile? kept))
                    {
                        reused.Add(CloneStep(kept));
                        continue;
                    }

                    string? backup = null;
                    string? backupHash = null;
                    if (previous is not null)
                    {
                        // The previous deployment already recorded the original baseline. Backing
                        // up the old payload would make an unload restore the old version instead.
                        backup = previous.Backup;
                        backupHash = previous.BackupHash;
                    }
                    else if (File.Exists(destination))
                    {
                        string stagedBackup = Paths.ResolveWithin(backupRoot, file.Destination);
                        Directory.CreateDirectory(Path.GetDirectoryName(stagedBackup)!);

                        // One streaming pass reads the original, writes the backup and computes the
                        // full SHA-256. The digest describes the exact bytes written, so a second
                        // read-back of a large asset is unnecessary.
                        backupHash = Hashing.CopyFileWithHash(destination, stagedBackup);
                        backup = PromoteBackup(stagedBackup, backupHash);
                    }

                    // Register the file and persist the journal before the destructive move. If the
                    // process dies after this point, startup recovery can still restore the original.
                    var record = new InstalledFile
                    {
                        Destination = file.Destination,
                        Backup = backup,
                        BackupHash = backupHash,
                        SourceSize = entry.Length,
                        SourceCrc = entry.Crc32,
                    };
                    installed.Add(record);
                    journal.Steps.Add(record);
                    _journal.Write(journal);

                    string temp = StagingPath(root, destination, "payload");
                    try
                    {
                        // Revalidate right before each write: shortens the window for a link swap
                        // between the initial check and the actual filesystem operation.
                        destination = Paths.ResolveWithin(root, file.Destination);
                        (_, string payloadHash) = Packages.ExtractEntryToFileAndHash(entry, temp, createNew: true);

                        destination = Paths.ResolveWithin(root, file.Destination);
                        record.InstalledHash = payloadHash;
                        if (!TryLinkPayload(temp, payloadHash, destination))
                        {
                            File.Move(temp, destination, true);
                        }
                    }
                    finally
                    {
                        TryDelete(temp);
                    }
                }
            }

            if (manifest is not null)
            {
                foreach (var patch in TextPatches.Parse(manifest))
                {
                    WritePatch(mod, patch, root, backupRoot, installed, journal, previousFiles);
                }

                WriteConfig(
                    mod,
                    manifest,
                    root,
                    backupRoot,
                    backupExisting: true,
                    transaction: installed,
                    journal: journal,
                    previous: previousFiles);
            }

            journal.Phase = DeploymentJournal.CommitPhase;
            _journal.Write(journal);
        }
        catch (Exception exception)
        {
            AppLog.Error($"Deploy failed for '{mod.Name}'.", exception);
            var failures = Rollback(installed, root);
            if (failures.Count > 0)
            {
                RecoveryWarning =
                    $"Deployment failed and {failures.Count} file(s) could not be restored: {string.Join(" ", failures)}";
                throw new InvalidOperationException(RecoveryWarning, exception);
            }

            _journal.Delete();
            throw;
        }

        mod.Installed = true;
        mod.InstalledFiles = installed.Concat(reused).ToList();
        mod.InstallId = installId;
        mod.LoadedAt = DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
        try
        {
            Store.Save();
        }
        catch (Exception exception)
        {
            RecoveryWarning =
                "Files were deployed, but the library record could not be saved. Restart VI Mod Manager to finish recovery.";
            AppLog.Error($"Deploy commit failed for '{mod.Name}'.", exception);
            throw new InvalidOperationException(RecoveryWarning, exception);
        }

        _journal.Delete();
        AppLog.Info(
            $"Deploy complete for '{mod.Name}': {installed.Count} written, {reused.Count} unchanged.");

        // Record the original-target baseline and deployed hashes for drift detection.
        Baselines.Capture(mod, root);

        bool recordDeployUndo = _undoSuppression == 0 && reuse is null;
        if (reuse is null)
        {
            AddHistory(
                "Deployed",
                mod.Name,
                $"{installed.Count} file(s)",
                new DeploymentSnapshot(mod.Id, false, null, null, null));
        }

        if (recordDeployUndo)
        {
            RecordUndo(new UndoRecord
            {
                Id = Guid.NewGuid().ToString("N"),
                Kind = UndoKinds.Deploy,
                Label = $"Deploy {mod.Name}",
                Detail = $"{installed.Count} file(s)",
                ModId = mod.Id,
                TargetDir = root,
            });
        }

        return mod.InstalledFiles.Count;
    }

    private static void VerifyPackageIntegrity(ModRecord mod, string package)
    {
        if (!File.Exists(package))
        {
            throw new PackageException("The package archive is missing from the library folder.");
        }

        if (string.IsNullOrWhiteSpace(mod.Sha256))
        {
            // Records created by older builds did not always store a package hash.
            return;
        }

        string actual = Hashing.Sha256File(package);
        if (!string.Equals(actual, mod.Sha256, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                "The package archive changed after it was imported. Remove and re-import it before deploying.");
        }
    }

    /// <summary>
    /// True when the config on disk still holds exactly the bytes this package wrote and its owned
    /// values already match the current saved settings. Unrelated keys are left alone either way,
    /// but an untouched file needs no rewrite, backup or journal entry.
    /// </summary>
    private static bool ConfigAlreadyCurrent(
        ModRecord mod,
        JsonObject manifest,
        string destination,
        string configRelative,
        InstalledFile existing)
    {
        if (!string.Equals(existing.Destination, configRelative, StringComparison.OrdinalIgnoreCase)
            || string.IsNullOrWhiteSpace(existing.InstalledHash)
            || !File.Exists(destination))
        {
            return false;
        }

        try
        {
            if (!string.Equals(
                    Hashing.Sha256File(destination),
                    existing.InstalledHash,
                    StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            var schema = ModConfig.ParseSchema(manifest["settings"] ?? manifest["variables"]);
            return !ConfigMerge.Merge(ModConfig.BuildValues(schema, mod.Config), destination).Changed;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or PackageException)
        {
            return false;
        }
    }

    public string ApplyConfig(ModRecord mod, string targetDir)
    {
        using var operation = EnterOperation();
        EnsureRecovered();

        string root = Path.GetFullPath(targetDir);
        if (!Directory.Exists(root))
        {
            throw new InvalidOperationException("Select a valid target folder first.");
        }

        JsonObject? manifest = ManifestFor(mod)
            ?? throw new InvalidOperationException("This package has no readable manifest.");
        string? declaredConfig = ModConfig.ConfigDestination(manifest);
        if (declaredConfig is null)
        {
            throw new InvalidOperationException("This package does not declare a config file in its manifest.");
        }

        string safeRelative = Paths.SafeRelative(declaredConfig);
        string configPath = Paths.ResolveWithin(root, safeRelative);
        var existing = mod.InstalledFiles.FirstOrDefault(file => file.Kind == "config");
        if (existing is not null && ConfigAlreadyCurrent(mod, manifest, configPath, safeRelative, existing))
        {
            // Nothing the package owns changed and the file was not edited outside the app. Skip the
            // journal and snapshot churn instead of rewriting an identical config.
            return existing.Destination;
        }

        mod.InstallId ??= Guid.NewGuid().ToString("N");
        string backupRoot = Path.Combine(BackupsDir, mod.InstallId);
        var journal = new DeploymentJournal
        {
            Operation = DeploymentJournal.ConfigOperation,
            Phase = DeploymentJournal.PreparePhase,
            ModId = mod.Id,
            ModName = mod.Name,
            TargetDir = root,
            InstallId = mod.InstallId,
            StartedAt = DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
        };
        _journal.Write(journal);

        InstalledFile entry;
        try
        {
            entry = WriteConfig(
                mod,
                manifest,
                root,
                backupRoot,
                backupExisting: existing is null,
                snapshotExisting: existing is not null,
                journal: journal,
                existing: existing)
                ?? throw new InvalidOperationException("The config file could not be written.");

            journal.Phase = DeploymentJournal.CommitPhase;
            _journal.Write(journal);
        }
        catch (Exception exception)
        {
            AppLog.Error($"Config write failed for '{mod.Name}'.", exception);
            if (journal.Phase == DeploymentJournal.PreparePhase)
            {
                var failures = Rollback(journal.Steps, root);
                if (failures.Count > 0)
                {
                    RecoveryWarning =
                        $"A config write failed and {failures.Count} file(s) could not be restored: {string.Join(" ", failures)}";
                    throw new InvalidOperationException(RecoveryWarning, exception);
                }

                _journal.Delete();
            }

            throw;
        }

        mod.InstalledFiles.RemoveAll(file => file.Destination == entry.Destination);
        mod.InstalledFiles.Add(entry);
        try
        {
            Store.Save();
        }
        catch (Exception exception)
        {
            RecoveryWarning =
                "The config file was written, but the library record could not be saved. Restart VI Mod Manager to finish recovery.";
            AppLog.Error($"Config commit failed for '{mod.Name}'.", exception);
            throw new InvalidOperationException(RecoveryWarning, exception);
        }

        _journal.Delete();
        PruneBackupBlobs();

        // Keep baseline drift detection in sync with the rewritten config file.
        Baselines.UpdateDeployedHashes(mod.Id, mod.InstalledFiles, root);

        AppLog.Info($"Config written for '{mod.Name}' at {entry.Destination}.");
        AddHistory("Values written", mod.Name, entry.Destination);
        return entry.Destination;
    }

    public LoadOutcome LoadMod(ModRecord mod, string targetDir)
    {
        using var operation = EnterOperation();
        EnsureRecovered();

        if (!mod.HasManifest && !mod.AutoDeploy)
        {
            throw new InvalidOperationException("This package has no manifest and auto-deploy is off.");
        }

        if (mod.Installed)
        {
            JsonObject? manifest = ManifestFor(mod);
            if (manifest is not null && ModConfig.ConfigDestination(manifest) is not null)
            {
                return new LoadOutcome { Status = "configured", ConfigPath = ApplyConfig(mod, targetDir) };
            }

            return new LoadOutcome { Status = "loaded" };
        }

        Install(mod, targetDir);
        JsonObject? installedManifest = ManifestFor(mod);
        return new LoadOutcome
        {
            Status = "installed",
            ConfigPath = installedManifest is null ? null : ModConfig.ConfigDestination(installedManifest),
        };
    }

    public LoadSummary LoadAll(string targetDir, IProgress<OperationProgress>? progress = null)
    {
        using var operation = EnterOperation();
        EnsureRecovered();

        if (!Directory.Exists(targetDir))
        {
            throw new InvalidOperationException("Select a valid target folder first.");
        }

        var summary = new LoadSummary();
        var newlyDeployed = new List<string>();
        string root = Path.GetFullPath(targetDir);

        var order = LoadOrder();
        int total = order.Count;
        int processed = 0;
        long bytesProcessed = 0;
        long startTicks = System.Diagnostics.Stopwatch.GetTimestamp();
        var reporter = new ProgressReporter("Deploy package set", progress);
        reporter.Report("start", 0, total, $"Deploying {total} package(s)…");

        // Bulk deployment is one action: undo restores everything it added in one step.
        using var undoSuppression = SuppressUndo();

        foreach (var mod in order)
        {
            if (RecoveryWarning is not null)
            {
                summary.Failed.Add((mod.Name, RecoveryWarning));
                break;
            }

            if (!mod.HasManifest && !mod.AutoDeploy)
            {
                summary.Skipped.Add((mod.Name, "No manifest and auto-deploy is off"));
                continue;
            }

            bool wasInstalled = mod.Installed;

            if (!mod.Installed)
            {
                DeploymentPlan plan = BuildPlan(mod, targetDir);
                if (!plan.CanDeploy)
                {
                    // Blocked packages are reported with the rest of the summary instead of being
                    // attempted one by one; unrelated packages and config-only sync still proceed.
                    summary.Failed.Add((mod.Name, string.Join(" ", plan.Blockers)));
                    continue;
                }
            }

            try
            {
                LoadMod(mod, targetDir);
                summary.Loaded.Add(mod.Name);
                if (!wasInstalled && mod.Installed)
                {
                    newlyDeployed.Add(mod.Id);
                }

                bytesProcessed += mod.InstalledFiles.Sum(file => file.SourceSize);
            }
            catch (Exception exception) when (
                exception is InvalidOperationException
                or PackageException
                or IOException
                or UnauthorizedAccessException
                or ArgumentException
                or NotSupportedException
                or System.Security.SecurityException)
            {
                summary.Failed.Add((mod.Name, exception.Message));
            }

            processed++;
            reporter.Report(
                "deploying",
                processed,
                total,
                mod.Name,
                bytesProcessed: bytesProcessed,
                totalBytes: total);
        }

        TimeSpan elapsed = System.Diagnostics.Stopwatch.GetElapsedTime(startTicks);
        summary.Duration = elapsed;
        ApplyBudget(summary, elapsed, total, bytesProcessed);
        reporter.Report("complete", total, total, $"{summary.Loaded.Count} deployed, {summary.Failed.Count} failed");

        AddHistory("Deployed package set", $"{summary.Loaded.Count} deployed, {summary.Failed.Count} failed");

        if (newlyDeployed.Count > 0)
        {
            RecordUndo(new UndoRecord
            {
                Id = Guid.NewGuid().ToString("N"),
                Kind = UndoKinds.DeploySet,
                Label = $"Deploy {newlyDeployed.Count} package(s)",
                Detail = $"{summary.Loaded.Count} deployed",
                TargetDir = root,
                ModIds = newlyDeployed,
            }, force: true);
        }

        return summary;
    }

    /// <summary>
    /// Finds destinations whose bytes on disk belong to another installed package. Ownership is
    /// decided by the recorded hash of the deployed bytes, not by load priority, because a user
    /// can deploy any single package in any order.
    /// </summary>
    private List<BackupRebase> PlanShadowRebases(ModRecord mod, string root, out HashSet<string> shadowed)
    {
        shadowed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var rebases = new List<BackupRebase>();
        var others = SnapshotMods()
            .Where(candidate => candidate.Installed && candidate.Id != mod.Id)
            .ToList();

        foreach (var file in mod.InstalledFiles)
        {
            string destination;
            try
            {
                destination = Paths.ResolveWithin(root, file.Destination);
            }
            catch (PackageException)
            {
                // Active-file preflight reports the unsafe path.
                continue;
            }

            if (!File.Exists(destination))
            {
                continue;
            }

            string actual;
            try
            {
                actual = Hashing.Sha256File(destination);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // Active-file preflight reports the unreadable file.
                continue;
            }

            if (!string.IsNullOrWhiteSpace(file.InstalledHash)
                && string.Equals(actual, file.InstalledHash, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            ModRecord? owner = others.FirstOrDefault(candidate => candidate.InstalledFiles.Any(installed =>
                installed.Destination.Equals(file.Destination, StringComparison.OrdinalIgnoreCase)
                && !string.IsNullOrWhiteSpace(installed.InstalledHash)
                && string.Equals(installed.InstalledHash, actual, StringComparison.OrdinalIgnoreCase)));
            if (owner is null)
            {
                // Unknown bytes are left to active-file preflight, which fails closed.
                continue;
            }

            shadowed.Add(file.Destination);
            rebases.Add(new BackupRebase
            {
                OwnerModId = owner.Id,
                Destination = file.Destination,
                Backup = file.Backup,
                BackupHash = file.BackupHash,
            });
        }

        return rebases;
    }

    /// <summary>Applies the recorded baseline transfers during both normal unload and recovery.</summary>
    private void ApplyRebases(IEnumerable<BackupRebase> rebases)
    {
        foreach (var rebase in rebases)
        {
            ModRecord? owner = Get(rebase.OwnerModId);
            if (owner is null || !owner.Installed)
            {
                continue;
            }

            foreach (var file in owner.InstalledFiles.Where(file =>
                         file.Destination.Equals(rebase.Destination, StringComparison.OrdinalIgnoreCase)))
            {
                file.Backup = rebase.Backup;
                file.BackupHash = rebase.BackupHash;
            }
        }
    }

    /// <summary>Checks backups that will be transferred without requiring the shadowed bytes to match.</summary>
    private List<string> PreflightBackups(IEnumerable<InstalledFile> files)
    {
        var problems = new List<string>();
        foreach (var file in files)
        {
            if (string.IsNullOrWhiteSpace(file.Backup))
            {
                continue;
            }

            try
            {
                string backupPath = Paths.ResolveWithin(BackupsDir, file.Backup!);
                if (!File.Exists(backupPath))
                {
                    problems.Add($"{file.Destination}: original backup is missing.");
                    continue;
                }

                if (!string.IsNullOrWhiteSpace(file.BackupHash)
                    && !string.Equals(
                        Hashing.Sha256File(backupPath),
                        file.BackupHash,
                        StringComparison.OrdinalIgnoreCase))
                {
                    problems.Add($"{file.Destination}: original backup is damaged.");
                }
            }
            catch (Exception exception)
            {
                problems.Add($"{file.Destination}: {exception.Message}");
            }
        }

        return problems;
    }

    public int Uninstall(ModRecord mod, string targetDir)
    {
        using var operation = EnterOperation();
        EnsureRecovered();

        string root = Path.GetFullPath(targetDir);
        if (!mod.Installed)
        {
            throw new InvalidOperationException("This package is not deployed.");
        }

        var rebases = PlanShadowRebases(mod, root, out var shadowed);
        var activeFiles = mod.InstalledFiles
            .Where(file => !shadowed.Contains(file.Destination))
            .ToList();
        var shadowedFiles = mod.InstalledFiles
            .Where(file => shadowed.Contains(file.Destination))
            .ToList();

        // Active files must still match the bytes this package deployed. Shadowed files hold
        // another package's bytes, so only the backups that will be transferred are checked.
        var problems = PreflightUninstall(activeFiles, root);
        problems.AddRange(PreflightBackups(shadowedFiles));
        if (problems.Count > 0)
        {
            throw new InvalidOperationException(
                "Refusing to unload because the target or backups are not in a known state: "
                + string.Join(" ", problems));
        }

        var steps = activeFiles.Select(CloneStep).ToList();
        steps.AddRange(shadowedFiles.Select(file =>
        {
            var clone = CloneStep(file);
            clone.Kind = "shadowed";
            return clone;
        }));

        var journal = new DeploymentJournal
        {
            Operation = DeploymentJournal.UninstallOperation,
            Phase = DeploymentJournal.PreparePhase,
            ModId = mod.Id,
            ModName = mod.Name,
            TargetDir = root,
            InstallId = mod.InstallId ?? "",
            StartedAt = DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
            Steps = steps,
            Rebases = rebases,
        };
        _journal.Write(journal);
        AppLog.Info($"Unload started for '{mod.Name}' ({mod.Id}) from {root}.");

        var (restored, failures) = RestoreUninstallSteps(journal.Steps, root, strict: true);
        if (failures.Count > 0)
        {
            RecoveryWarning =
                $"Unload was interrupted and {failures.Count} file(s) could not be restored: {string.Join(" ", failures)}";
            AppLog.Error(RecoveryWarning);
            throw new InvalidOperationException(RecoveryWarning);
        }

        try
        {
            journal.Phase = DeploymentJournal.CommitPhase;
            _journal.Write(journal);
        }
        catch (Exception exception)
        {
            RecoveryWarning =
                "Files were restored, but the operation record could not be updated. Restart VI Mod Manager to finish recovery.";
            AppLog.Error($"Unload commit failed for '{mod.Name}'.", exception);
            throw new InvalidOperationException(RecoveryWarning, exception);
        }

        // Hand the true original baseline to the package that now owns any shadowed paths. The
        // journal already records these transfers, so recovery can repeat them after a crash.
        ApplyRebases(journal.Rebases);

        // Transfer drift baselines for shadowed paths to the owning package, then drop ours.
        foreach (BackupRebase rebase in journal.Rebases)
        {
            bool existed = !string.IsNullOrWhiteSpace(rebase.Backup);
            Baselines.Rebase(rebase.Destination, rebase.OwnerModId, rebase.BackupHash, existed, root);
        }

        Baselines.Remove(mod.Id, root);

        mod.Installed = false;
        mod.InstalledFiles = new List<InstalledFile>();
        mod.InstallId = null;
        mod.LoadedAt = null;
        try
        {
            Store.Save();
        }
        catch (Exception exception)
        {
            RecoveryWarning =
                "Files were restored, but the library record could not be saved. Restart VI Mod Manager to finish recovery.";
            AppLog.Error($"Unload record save failed for '{mod.Name}'.", exception);
            throw new InvalidOperationException(RecoveryWarning, exception);
        }

        _journal.Delete();
        PruneBackupBlobs();
        AppLog.Info($"Unload complete for '{mod.Name}': {restored} original file(s) restored.");
        AddHistory(
            "Unloaded",
            mod.Name,
            $"{restored} original file(s) restored",
            new DeploymentSnapshot(mod.Id, true, mod.Package, mod.Sha256, null));

        if (_undoSuppression == 0)
        {
            RecordUndo(new UndoRecord
            {
                Id = Guid.NewGuid().ToString("N"),
                Kind = UndoKinds.Unload,
                Label = $"Unload {mod.Name}",
                Detail = $"{restored} original file(s) restored",
                ModId = mod.Id,
                TargetDir = root,
            });
        }

        return restored;
    }

    private static InstalledFile CloneStep(InstalledFile file) => new()
    {
        Destination = file.Destination,
        Backup = file.Backup,
        BackupHash = file.BackupHash,
        InstalledHash = file.InstalledHash,
        SourceSize = file.SourceSize,
        SourceCrc = file.SourceCrc,
        Kind = file.Kind,
    };

    /// <summary>
    /// Verifies every deployed file and backup before an unload starts. Files that were already
    /// restored by a previous interrupted attempt are treated as valid, so a retry is safe.
    /// </summary>
    private List<string> PreflightUninstall(IEnumerable<InstalledFile> files, string root)
    {
        var problems = new List<string>();
        foreach (var file in files)
        {
            try
            {
                string destination = Paths.ResolveWithin(root, file.Destination);
                string? backupPath = null;
                if (!string.IsNullOrWhiteSpace(file.Backup))
                {
                    backupPath = Paths.ResolveWithin(BackupsDir, file.Backup!);
                    if (!File.Exists(backupPath))
                    {
                        problems.Add($"{file.Destination}: original backup is missing.");
                        continue;
                    }

                    if (!string.IsNullOrWhiteSpace(file.BackupHash)
                        && !string.Equals(
                            Hashing.Sha256File(backupPath),
                            file.BackupHash,
                            StringComparison.OrdinalIgnoreCase))
                    {
                        problems.Add($"{file.Destination}: original backup is damaged.");
                        continue;
                    }
                }

                if (!File.Exists(destination))
                {
                    continue;
                }

                string actual = Hashing.Sha256File(destination);
                bool alreadyRestored = !string.IsNullOrWhiteSpace(file.BackupHash)
                    && string.Equals(actual, file.BackupHash, StringComparison.OrdinalIgnoreCase);
                if (!alreadyRestored
                    && !string.IsNullOrWhiteSpace(file.InstalledHash)
                    && !string.Equals(actual, file.InstalledHash, StringComparison.OrdinalIgnoreCase))
                {
                    problems.Add($"{file.Destination}: file changed since deployment.");
                }
            }
            catch (Exception exception)
            {
                problems.Add($"{file.Destination}: {exception.Message}");
            }
        }

        return problems;
    }

    /// <summary>
    /// Fail closed when a target file no longer matches the hash recorded at deployment. Recovery
    /// must never overwrite or delete a change made outside VI Mod Manager.
    /// </summary>
    private static void VerifyExpectedDeployment(string actual, InstalledFile file, string destination)
    {
        if (string.IsNullOrWhiteSpace(file.InstalledHash)
            || !string.Equals(actual, file.InstalledHash, StringComparison.OrdinalIgnoreCase))
        {
            throw new IOException(
                $"{file.Destination}: changed outside VI Mod Manager; refusing to overwrite {destination}. " +
                "Restore the expected content and retry recovery.");
        }
    }

    /// <summary>Restores originals or deletes files that did not exist before deployment.</summary>
    private (int Restored, List<string> Failures) RestoreUninstallSteps(
        IEnumerable<InstalledFile> files,
        string root,
        bool strict = false)
    {
        int restored = 0;
        var failures = new List<string>();
        foreach (var file in files.Reverse())
        {
            if (string.Equals(file.Kind, "shadowed", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            try
            {
                string destination = Paths.ResolveWithin(root, file.Destination);
                if (!string.IsNullOrWhiteSpace(file.Backup))
                {
                    string backupPath = Paths.ResolveWithin(BackupsDir, file.Backup!);
                    if (!File.Exists(backupPath))
                    {
                        failures.Add($"{file.Destination}: backup is missing.");
                        continue;
                    }

                    if (!string.IsNullOrWhiteSpace(file.BackupHash)
                        && !string.Equals(
                            Hashing.Sha256File(backupPath),
                            file.BackupHash,
                            StringComparison.OrdinalIgnoreCase))
                    {
                        failures.Add($"{file.Destination}: backup is damaged.");
                        continue;
                    }

                    if (File.Exists(destination))
                    {
                        string actual = Hashing.Sha256File(destination);
                        if (!string.IsNullOrWhiteSpace(file.BackupHash)
                            && string.Equals(actual, file.BackupHash, StringComparison.OrdinalIgnoreCase))
                        {
                            // A previous attempt already restored this file.
                            continue;
                        }

                        if (strict)
                        {
                            VerifyExpectedDeployment(actual, file, destination);
                        }
                    }

                    Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                    ReplaceFromBackup(backupPath, file.BackupHash, destination, root, "restore");
                    restored++;
                }
                else if (File.Exists(destination))
                {
                    if (strict)
                    {
                        VerifyExpectedDeployment(Hashing.Sha256File(destination), file, destination);
                    }

                    File.Delete(destination);
                }
            }
            catch (Exception exception)
            {
                failures.Add($"{file.Destination}: {exception.Message}");
            }
        }

        return (restored, failures);
    }

    /// <summary>
    /// Restores a failed install so a package cannot leave half-deployed files behind. Failures
    /// are returned instead of swallowed, because an incomplete rollback changes what the user
    /// must be told (and may require manual repair).
    /// </summary>
    private List<string> Rollback(IEnumerable<InstalledFile> installed, string targetDir)
    {
        var failures = new List<string>();
        foreach (var file in installed.Reverse())
        {
            try
            {
                string destination = Paths.ResolveWithin(targetDir, file.Destination);
                string? snapshot = !string.IsNullOrWhiteSpace(file.TransactionBackup)
                    ? Paths.ResolveWithin(BackupsDir, file.TransactionBackup!)
                    : null;
                string? backup = !string.IsNullOrWhiteSpace(file.Backup) && snapshot is null
                    ? Paths.ResolveWithin(BackupsDir, file.Backup!)
                    : null;
                string? hash = snapshot is not null ? file.TransactionBackupHash : file.BackupHash;

                if (snapshot is not null || backup is not null)
                {
                    string source = snapshot ?? backup!;
                    if (!File.Exists(source))
                    {
                        failures.Add($"{file.Destination}: backup is missing.");
                        continue;
                    }

                    Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                    ReplaceFromBackup(source, hash, destination, targetDir, "rollback");
                }
                else if (File.Exists(destination))
                {
                    File.Delete(destination);
                }
            }
            catch (Exception exception)
            {
                // Rollback is best-effort: record the failure and keep restoring the rest.
                failures.Add($"{file.Destination}: {exception.Message}");
            }
        }

        return failures;
    }

    private const string BackupBlobFolder = "blobs";

    /// <summary>
    /// Moves a freshly hashed backup into a content-addressed store. Identical originals share one
    /// blob, so overlapping mods no longer duplicate multi-gigabyte backup files.
    /// </summary>
    private string PromoteBackup(string staged, string hash)
    {
        string relative = $"{BackupBlobFolder}/{hash[..2]}/{hash}";
        string blob = Paths.ResolveWithin(BackupsDir, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(blob)!);
        if (File.Exists(blob))
        {
            TryDelete(staged);
        }
        else
        {
            File.Move(staged, blob, true);
        }

        return relative;
    }

    /// <summary>
    /// Removes unreferenced content-addressed blobs and superseded config transaction snapshots.
    /// Every path that is still referenced by a deployed package is retained so rollback works.
    /// </summary>
    public int PruneBackupBlobs()
    {
        var referenced = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var mod in SnapshotMods())
        {
            foreach (var file in mod.InstalledFiles)
            {
                if (!string.IsNullOrWhiteSpace(file.Backup)
                    && file.Backup.StartsWith(BackupBlobFolder + "/", StringComparison.OrdinalIgnoreCase))
                {
                    referenced.Add(file.Backup);
                }

                if (!string.IsNullOrWhiteSpace(file.TransactionBackup))
                {
                    referenced.Add(file.TransactionBackup);
                }
            }
        }

        int removed = 0;
        string blobRoot = Path.Combine(BackupsDir, BackupBlobFolder);
        if (Directory.Exists(blobRoot))
        {
            removed += PruneUnreferencedFiles(blobRoot, referenced);
        }

        // Each config update snapshots the previous generated file under transaction-<guid>.
        // After the new file is committed that snapshot is no longer referenced and would
        // otherwise accumulate indefinitely.
        try
        {
            foreach (string directory in Directory.EnumerateDirectories(
                BackupsDir, "transaction-*", SearchOption.AllDirectories))
            {
                removed += PruneUnreferencedFiles(directory, referenced);
                try
                {
                    // Non-recursive: a referenced snapshot keeps its directory in place.
                    Directory.Delete(directory);
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    // Keep a non-empty directory for a later pass.
                }
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn($"Could not scan transaction snapshots for pruning: {exception.Message}");
        }

        return removed;
    }

    private int PruneUnreferencedFiles(string root, HashSet<string> referenced)
    {
        int removed = 0;
        try
        {
            foreach (string file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
            {
                string relative = Path.GetRelativePath(BackupsDir, file).Replace('\\', '/');
                if (referenced.Contains(relative))
                {
                    continue;
                }

                try
                {
                    File.Delete(file);
                    removed++;
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    // Keep an unreachable file for a later pass instead of breaking the operation.
                }
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn($"Could not scan '{root}' for pruning: {exception.Message}");
        }

        return removed;
    }

    /// <summary>
    /// Applies one manifest-declared patch to a text file. The existing file is backed up first and
    /// the new bytes are staged and moved into place, so a patch failure rolls back with the rest of
    /// the install and an unload restores the original through the same backup chain.
    /// </summary>
    private InstalledFile WritePatch(
        ModRecord mod,
        TextPatch patch,
        string targetDir,
        string backupRoot,
        List<InstalledFile> transaction,
        DeploymentJournal journal,
        IReadOnlyDictionary<string, InstalledFile>? previous = null)
    {
        string safeRelative = Paths.SafeRelative(patch.File);
        string destination = Paths.ResolveWithin(targetDir, safeRelative);
        InstalledFile? prior = null;
        previous?.TryGetValue(safeRelative, out prior);

        string? existingText = null;
        if (File.Exists(destination))
        {
            if (new FileInfo(destination).Length > TextPatches.MaxBytes)
            {
                throw new PackageException(
                    $"The patch target {safeRelative} is larger than {TextPatches.MaxBytes} bytes and was not patched.");
            }

            existingText = File.ReadAllText(destination);
        }

        // Compute the new text before touching anything, so a malformed target aborts the install
        // while every destination still holds its original bytes.
        string updated = TextPatches.Apply(safeRelative, existingText, patch);
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);

        string? backup = null;
        string? backupHash = null;
        if (prior is not null)
        {
            backup = prior.Backup;
            backupHash = prior.BackupHash;
        }
        else if (File.Exists(destination))
        {
            string stagedBackup = Paths.ResolveWithin(backupRoot, safeRelative);
            Directory.CreateDirectory(Path.GetDirectoryName(stagedBackup)!);
            backupHash = Hashing.CopyFileWithHash(destination, stagedBackup);
            backup = PromoteBackup(stagedBackup, backupHash);
        }

        var record = new InstalledFile
        {
            Destination = safeRelative,
            Backup = backup,
            BackupHash = backupHash,
            Kind = "patch",
        };
        transaction.Add(record);
        journal.Steps.Add(record);
        _journal.Write(journal);

        string temp = StagingPath(targetDir, destination, "patch");
        try
        {
            destination = Paths.ResolveWithin(targetDir, safeRelative);
            WriteNewText(temp, updated);
            destination = Paths.ResolveWithin(targetDir, safeRelative);
            File.Move(temp, destination, true);
            record.InstalledHash = Hashing.Sha256File(destination);
        }
        finally
        {
            TryDelete(temp);
        }

        AppLog.Info($"Patched {safeRelative} for '{mod.Name}' ({patch.Set.Count} key(s)).");
        return record;
    }

    private InstalledFile? WriteConfig(
        ModRecord mod,
        JsonObject manifest,
        string targetDir,
        string backupRoot,
        bool backupExisting,
        bool snapshotExisting = false,
        List<InstalledFile>? transaction = null,
        DeploymentJournal? journal = null,
        InstalledFile? existing = null,
        IReadOnlyDictionary<string, InstalledFile>? previous = null)
    {
        string? relative = ModConfig.ConfigDestination(manifest);
        if (relative is null)
        {
            return null;
        }

        string safeRelative = Paths.SafeRelative(relative);
        string destination = Paths.ResolveWithin(targetDir, safeRelative);
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);

        if (existing is null && previous?.GetValueOrDefault(safeRelative) is { Kind: "config" } prior)
        {
            existing = prior;
        }

        string? backup = null;
        string? backupHash = null;
        if (backupExisting && existing is null && File.Exists(destination))
        {
            string stagedBackup = Paths.ResolveWithin(backupRoot, safeRelative);
            Directory.CreateDirectory(Path.GetDirectoryName(stagedBackup)!);
            string backupDigest = Hashing.CopyFileWithHash(destination, stagedBackup);
            backup = PromoteBackup(stagedBackup, backupDigest);
            backupHash = backupDigest;
        }
        else if (existing?.Backup is not null)
        {
            // Re-syncing values must keep the original pre-deployment backup.
            backup = existing.Backup;
            backupHash = existing.BackupHash;
        }

        // A generated config has no original backup. Snapshot the current generated file for this
        // update transaction so a failed write can restore it instead of deleting it.
        string? transactionBackup = null;
        string? transactionBackupHash = null;
        if (snapshotExisting && File.Exists(destination))
        {
            string snapshot = Paths.ResolveWithin(
                backupRoot,
                $"transaction-{Guid.NewGuid():N}/{safeRelative}");
            Directory.CreateDirectory(Path.GetDirectoryName(snapshot)!);
            transactionBackupHash = Hashing.CopyFileWithHash(destination, snapshot);
            transactionBackup = Path.GetRelativePath(BackupsDir, snapshot).Replace('\\', '/');
        }

        var schema = ModConfig.ParseSchema(manifest["settings"] ?? manifest["variables"]);
        ConfigMergeResult merge = ConfigMerge.Merge(ModConfig.BuildValues(schema, mod.Config), destination);
        foreach (string note in merge.Notes)
        {
            AppLog.Warn($"Config merge for '{mod.Name}' at {safeRelative}: {note}");
        }

        var entry = new InstalledFile
        {
            Destination = safeRelative,
            Backup = backup,
            BackupHash = backupHash,
            TransactionBackup = transactionBackup,
            TransactionBackupHash = transactionBackupHash,
            Kind = "config",
        };

        // Register before the write for the same reason as payload files: a failure after the
        // atomic move must still leave rollback with a record it can restore.
        transaction?.Add(entry);
        if (journal is not null)
        {
            journal.Steps.Add(entry);
            _journal.Write(journal);
        }

        string temp = StagingPath(targetDir, destination, "config");
        try
        {
            destination = Paths.ResolveWithin(targetDir, safeRelative);
            WriteNewText(temp, merge.Values.ToJsonString(ConfigJson) + Environment.NewLine);
            destination = Paths.ResolveWithin(targetDir, safeRelative);
            File.Move(temp, destination, true);
            entry.InstalledHash = Hashing.Sha256File(destination);
        }
        finally
        {
            TryDelete(temp);
        }

        return entry;
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // A leftover temp file is harmless compared with masking the original failure.
        }
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, true);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Best effort: the OS temp folder is cleaned up eventually.
        }
    }

    /// <summary>
    /// Builds a unique staging path beside the destination. The parent directory is resolved again
    /// to reject reparse points, and CreateNew below refuses an existing file or link at the path.
    /// </summary>
    private static string StagingPath(string root, string destination, string label)
    {
        string directory = Path.GetDirectoryName(destination)!;
        string relativeDirectory = Path.GetRelativePath(root, directory).Replace('\\', '/');
        _ = Paths.ResolveWithin(root, relativeDirectory + "/.vmm-stage-probe");

        for (int attempt = 0; attempt < 8; attempt++)
        {
            string candidate = Path.Combine(directory, $".vmm-{label}-{Guid.NewGuid():N}.tmp");
            if (!File.Exists(candidate) && !Directory.Exists(candidate) && !Paths.IsReparsePoint(candidate))
            {
                return candidate;
            }
        }

        throw new IOException("A unique staging file could not be created beside the destination.");
    }

    /// <summary>Writes a new staging file without ever truncating an existing path.</summary>
    private static void WriteNewText(string path, string text)
    {
        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        using var writer = new StreamWriter(stream, new UTF8Encoding(false));
        writer.Write(text);
        writer.Flush();
        stream.Flush(true);
    }

    /// <summary>Copies a verified backup into a unique staging file, then replaces the destination.</summary>
    private static void ReplaceFromBackup(
        string backup,
        string? expectedHash,
        string destination,
        string root,
        string label)
    {
        if (!string.IsNullOrWhiteSpace(expectedHash)
            && !string.Equals(Hashing.Sha256File(backup), expectedHash, StringComparison.OrdinalIgnoreCase))
        {
            throw new IOException("The backup does not match its recorded hash.");
        }

        string staging = StagingPath(root, destination, label);
        try
        {
            using (var input = new FileStream(backup, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (var output = new FileStream(staging, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                input.CopyTo(output);
                output.Flush(true);
            }

            File.Move(staging, destination, true);
        }
        finally
        {
            TryDelete(staging);
        }
    }

    // ------------------------------------------------------------------ profiles
    public List<ModProfile> ListProfiles() =>
        Profiles?.Current.Profiles
            .OrderByDescending(profile => profile.CreatedAt, StringComparer.Ordinal)
            .ThenBy(profile => profile.Name, StringComparer.OrdinalIgnoreCase)
            .ToList() ?? new List<ModProfile>();

    public ModProfile SaveProfile(string name)
    {
        using var operation = EnterOperation();
        if (Profiles is null)
        {
            throw new InvalidOperationException("Profiles are not available in this data root.");
        }

        name = name.Trim();
        if (name.Length == 0)
        {
            throw new InvalidOperationException("Profile name cannot be empty.");
        }

        var profile = new ModProfile
        {
            Id = Guid.NewGuid().ToString("N"),
            Name = name,
            CreatedAt = DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
        };

        foreach (var mod in SnapshotMods())
        {
            profile.Enabled[mod.Id] = mod.Enabled;
            profile.Config[mod.Id] = new Dictionary<string, string>(mod.Config, StringComparer.Ordinal);
        }

        Profiles.Current.Profiles.RemoveAll(candidate => candidate.Id == profile.Id);
        Profiles.Current.Profiles.Insert(0, profile);
        if (Profiles.Current.Profiles.Count > 100)
        {
            Profiles.Current.Profiles.RemoveRange(100, Profiles.Current.Profiles.Count - 100);
        }

        Profiles.Save();
        AddHistory("Profile saved", name, $"{profile.Enabled.Count} mod(s)");
        return profile;
    }

    public int ApplyProfile(ModProfile profile, string? targetDir = null)
    {
        using var operation = EnterOperation();
        EnsureRecovered();

        int applied = 0;
        foreach (var mod in SnapshotMods())
        {
            if (profile.Enabled.TryGetValue(mod.Id, out bool enabled))
            {
                mod.Enabled = enabled;
            }

            if (profile.Config.TryGetValue(mod.Id, out Dictionary<string, string>? values))
            {
                mod.Config = new Dictionary<string, string>(values, StringComparer.Ordinal);
                applied++;
            }
        }

        Store.Save();

        if (!string.IsNullOrWhiteSpace(targetDir) && Directory.Exists(targetDir))
        {
            foreach (var mod in SnapshotMods().Where(mod => mod.Installed))
            {
                JsonObject? manifest = ManifestFor(mod);
                if (manifest is not null && ModConfig.ConfigDestination(manifest) is not null)
                {
                    try
                    {
                        ApplyConfig(mod, targetDir);
                    }
                    catch (Exception exception) when (exception is IOException or PackageException or UnauthorizedAccessException or InvalidOperationException)
                    {
                        // Keep applying the rest of the profile; report it in history.
                        AddHistory("Profile config skipped", mod.Name, exception.Message);
                    }
                }
            }
        }

        AddHistory("Profile applied", profile.Name, $"{applied} package configuration(s)");
        return applied;
    }

    /// <summary>
    /// Applies a profile and makes the target match it: packages the profile disables are unloaded,
    /// enabled packages that are not deployed are installed in load order, and unchanged packages
    /// are left exactly as they are. Existing incremental and hard-link paths are reused, so only
    /// real differences touch the disk. A failure in one package does not stop the rest.
    /// </summary>
    /// <summary>
    /// Computes what a profile switch would unload, deploy or leave alone without changing
    /// anything. A blocked package is reported instead of being attempted.
    /// </summary>
    public ProfileSwitchPlan PlanProfileSwitch(ModProfile profile, string? targetDir)
    {
        var unload = new List<ModRecord>();
        var deploy = new List<ModRecord>();
        var unchanged = new List<ModRecord>();
        var skipped = new List<(string Name, string Why)>();
        bool hasTarget = !string.IsNullOrWhiteSpace(targetDir) && Directory.Exists(targetDir);
        string root = hasTarget ? Path.GetFullPath(targetDir!) : "";

        foreach (ModRecord mod in SnapshotMods())
        {
            bool desired = profile.Enabled.TryGetValue(mod.Id, out bool saved) ? saved : mod.Enabled;
            if (mod.Installed && !desired)
            {
                if (hasTarget)
                {
                    unload.Add(mod);
                }
                else
                {
                    unchanged.Add(mod);
                }

                continue;
            }

            if (!mod.Installed && desired)
            {
                if (!hasTarget)
                {
                    unchanged.Add(mod);
                    continue;
                }

                if (!mod.HasManifest && !mod.AutoDeploy)
                {
                    skipped.Add((mod.Name, "No manifest and auto-deploy is off"));
                    continue;
                }

                DeploymentPlan plan = BuildPlan(mod, root);
                if (!plan.CanDeploy)
                {
                    skipped.Add((mod.Name, string.Join(" ", plan.Blockers)));
                    continue;
                }

                deploy.Add(mod);
                continue;
            }

            unchanged.Add(mod);
        }

        return new ProfileSwitchPlan(unload, deploy, unchanged, skipped);
    }

    public ProfileSwitchResult SwitchProfile(ModProfile profile, string? targetDir)
    {
        using var operation = EnterOperation();
        EnsureRecovered();
        using var undoSuppression = SuppressUndo();

        // Plan from the current state, before the profile rewrites Enabled flags.
        ProfileSwitchPlan plan = PlanProfileSwitch(profile, targetDir);
        var result = new ProfileSwitchResult { ConfigsApplied = ApplyProfile(profile, targetDir) };
        if (string.IsNullOrWhiteSpace(targetDir) || !Directory.Exists(targetDir))
        {
            return result;
        }

        string root = Path.GetFullPath(targetDir);
        foreach (ModRecord mod in plan.ToUnload)
        {
            try
            {
                Uninstall(mod, root);
                result.Unloaded.Add(mod.Name);
            }
            catch (Exception exception) when (
                exception is InvalidOperationException or PackageException or IOException
                or UnauthorizedAccessException or ArgumentException or NotSupportedException
                or System.Security.SecurityException)
            {
                result.Failed.Add((mod.Name, exception.Message));
            }
        }

        foreach (ModRecord mod in plan.ToDeploy)
        {
            try
            {
                Install(mod, root);
                result.Deployed.Add(mod.Name);
            }
            catch (Exception exception) when (
                exception is InvalidOperationException or PackageException or IOException
                or UnauthorizedAccessException or ArgumentException or NotSupportedException
                or System.Security.SecurityException)
            {
                result.Failed.Add((mod.Name, exception.Message));
            }
        }

        foreach (ModRecord mod in plan.Unchanged)
        {
            result.Unchanged.Add(mod.Name);
        }

        result.Skipped.AddRange(plan.Skipped);

        AddHistory("Profile switched", profile.Name,
            $"{result.Deployed.Count} deployed, {result.Unloaded.Count} unloaded, {result.Failed.Count} failed");

        if (plan.ToDeploy.Count > 0 || plan.ToUnload.Count > 0)
        {
            RecordUndo(new UndoRecord
            {
                Id = Guid.NewGuid().ToString("N"),
                Kind = UndoKinds.ProfileSwitch,
                Label = $"Switch to profile {profile.Name}",
                Detail = $"{result.Deployed.Count} deployed, {result.Unloaded.Count} unloaded",
                TargetDir = root,
                ModIds = plan.ToDeploy.Select(mod => mod.Id).ToList(),
                RestoreInstalledIds = plan.ToUnload.Select(mod => mod.Id).ToList(),
            }, force: _undoSuppression <= 1);
        }

        return result;
    }

    public ModpackDocument BuildModpack(string name, ModProfile? profile) =>
        ModpackBundles.Build(name, ListMods(), profile, Store.Current.FileOverrides);

    /// <summary>
    /// Applies a metadata-only modpack to mods that are already in the library. Entries whose
    /// packages are not installed are returned so the caller can offer their download links.
    /// </summary>
    public ModpackApplyResult ApplyModpack(ModpackDocument document)
    {
        using var operation = EnterOperation();
        EnsureRecovered();

        var mods = SnapshotMods();
        var matched = new HashSet<string>(StringComparer.Ordinal);
        var missing = new List<ModpackEntry>();
        var warnings = new List<string>(document.Warnings);
        int applied = 0;
        int order = 0;

        foreach (ModpackEntry entry in document.Entries)
        {
            ModRecord? mod = ModpackBundles.FindMatch(entry, mods);
            if (mod is null)
            {
                missing.Add(entry);
                continue;
            }

            if (!matched.Add(mod.Id))
            {
                warnings.Add($"Skipped a duplicate entry for {mod.Name}.");
                continue;
            }

            mod.Enabled = entry.Enabled;
            mod.Priority = order++;

            var values = new Dictionary<string, string>(StringComparer.Ordinal);
            List<ConfigField> schema = SchemaFor(mod);
            foreach (var pair in entry.Config)
            {
                ConfigField? field = schema.FirstOrDefault(candidate => candidate.Key == pair.Key);
                values[pair.Key] = field is null ? pair.Value : ModConfig.Coerce(field, pair.Value);
            }

            mod.Config = values;

            var knownGroups = GroupsFor(mod).Select(group => group.Id)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            mod.UseDefaultFileGroups = entry.UseDefaultGroups;
            mod.SelectedFileGroups = entry.SelectedGroups
                .Where(group => knownGroups.Contains(group))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (entry.Sha256.Length > 0
                && !string.Equals(entry.Sha256, mod.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                warnings.Add($"{mod.Name}: the local package hash differs from the shared list.");
            }

            applied++;
        }

        Store.Current.FileOverrides.Clear();
        foreach (ModpackFileOverride shared in document.FileOverrides)
        {
            ModRecord? winner = mods.FirstOrDefault(mod =>
                string.Equals(mod.Name, shared.Winner, StringComparison.OrdinalIgnoreCase));
            if (winner is null || !matched.Contains(winner.Id))
            {
                warnings.Add($"Skipped a per-file override for {shared.Winner}: that package is not in this modpack.");
                continue;
            }

            try
            {
                SetFileOverride(shared.Destination, winner.Id);
            }
            catch (PackageException exception)
            {
                warnings.Add($"Skipped a per-file override: {exception.Message}");
            }
        }

        int tail = 1000;
        foreach (ModRecord mod in mods.Where(mod => !matched.Contains(mod.Id)))
        {
            mod.Priority = tail++;
        }

        Store.Save();
        AddHistory("Modpack applied", document.Name, $"{applied} matched, {missing.Count} to fetch");
        return new ModpackApplyResult(applied, missing, warnings);
    }

    public void RenameProfile(ModProfile profile, string name)
    {
        using var operation = EnterOperation();
        if (Profiles is null)
        {
            throw new InvalidOperationException("Profiles are not available in this data root.");
        }

        name = name.Trim();
        if (name.Length == 0)
        {
            throw new InvalidOperationException("Profile name cannot be empty.");
        }

        profile.Name = name;
        Profiles.Save();
        AddHistory("Profile renamed", name);
    }

    public void DeleteProfile(ModProfile profile)
    {
        using var operation = EnterOperation();
        if (Profiles is null)
        {
            throw new InvalidOperationException("Profiles are not available in this data root.");
        }

        ModProfile? removed = Profiles.Current.Profiles.FirstOrDefault(candidate => candidate.Id == profile.Id);
        string removedJson = System.Text.Json.JsonSerializer.Serialize(profile, SafetyJson.Options);

        Profiles.Current.Profiles.RemoveAll(candidate => candidate.Id == profile.Id);
        Profiles.Save();
        AddHistory("Profile deleted", profile.Name);

        // Destructive but reversible: one-step undo restores the full profile.
        if (_undoSuppression == 0)
        {
            RecordUndo(new UndoRecord
            {
                Id = Guid.NewGuid().ToString("N"),
                Kind = UndoKinds.RemoveProfile,
                Label = $"Delete profile {profile.Name}",
                RestoreModJson = removed is null ? removedJson : System.Text.Json.JsonSerializer.Serialize(removed, SafetyJson.Options),
            });
        }
    }

    // ------------------------------------------------------------------ async IO
    public Task<(ModRecord Record, PackageContents Info)> ImportPackageAsync(
        string path,
        PackageSource? source = null) => Task.Run(() => ImportPackage(path, source));
    public Task<int> InstallAsync(ModRecord mod, string targetDir) => Task.Run(() => Install(mod, targetDir));
    public Task<LoadOutcome> LoadModAsync(ModRecord mod, string targetDir) => Task.Run(() => LoadMod(mod, targetDir));
    public Task<LoadSummary> LoadAllAsync(string targetDir, IProgress<OperationProgress>? progress = null) =>
        Task.Run(() => LoadAll(targetDir, progress));
    public Task<int> UninstallAsync(ModRecord mod, string targetDir) => Task.Run(() => Uninstall(mod, targetDir));

    public void ClearHistory()
    {
        using var operation = EnterOperation();

        // Snapshot the full log before clearing, and move restorable archives to trash instead of
        // deleting them. One-step undo restores both.
        string historyJson = System.Text.Json.JsonSerializer.Serialize(
            new HistoryDatabase { Entries = History.Current.Entries.ToList() },
            SafetyJson.Options);
        string? trashedHistoryId = null;

        if (Directory.Exists(HistoryDir))
        {
            try
            {
                TrashEntry trashed = Trash.MoveDirectory("history", "Activity log archives", HistoryDir, HistoryDir);
                trashedHistoryId = trashed.Id;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                AppLog.Warn($"History archives could not be moved to trash: {exception.Message}");
            }
        }

        History.Current.Entries.Clear();
        History.Save();

        if (_undoSuppression == 0)
        {
            RecordUndo(new UndoRecord
            {
                Id = Guid.NewGuid().ToString("N"),
                Kind = UndoKinds.ClearHistory,
                Label = "Clear activity log",
                Detail = "Activity log and archives moved to trash",
                RestoreHistoryJson = historyJson,
                TrashIds = trashedHistoryId is null ? new List<string>() : new List<string> { trashedHistoryId },
            });
        }
    }

    // ------------------------------------------------------------------ undo & trash

    /// <summary>Short description of the last reversible action, or null when nothing can be undone.</summary>
    public string? UndoLabel => Undo.Last?.Label;

    /// <summary>Kind of the last reversible action, or null when nothing can be undone.</summary>
    public string? UndoKind => Undo.Last?.Kind;

    public IReadOnlyList<TrashEntry> ListTrash() => Trash.List();

    /// <summary>Moves one recycle-bin entry back to the path it was removed from.</summary>
    public void RestoreTrash(TrashEntry entry)
    {
        using var operation = EnterOperation();
        Trash.RestoreTo(entry, entry.OriginalPath);
    }

    /// <summary>Permanently deletes one recycle-bin entry.</summary>
    public void DeleteTrash(TrashEntry entry)
    {
        using var operation = EnterOperation();
        Trash.Delete(entry);
    }

    public void EmptyTrash()
    {
        using var operation = EnterOperation();
        Trash.Empty();
    }

    public void PruneTrash(int retentionDays, int maxItems)
    {
        using var operation = EnterOperation();
        Trash.Prune(retentionDays, maxItems);

        UndoRecord? last = Undo.Last;
        if (last is not null)
        {
            HashSet<string> remainingTrashIds = Trash.List()
                .Select(entry => entry.Id)
                .ToHashSet(StringComparer.Ordinal);
            if (last.TrashIds.Any(id => !remainingTrashIds.Contains(id)))
            {
                // Expired trash can no longer support undo; drop the stale record and its snapshots.
                Undo.Clear();
            }
        }
    }

    public BaselineDrift DetectBaselineDrift(ModRecord mod, string targetDir) =>
        Baselines.Detect(mod, targetDir);

    public IReadOnlyList<BaselineRecord> ListBaselines() => Baselines.List();

    /// <summary>Records a metadata-only pristine snapshot of the target folder.</summary>
    public TreeBaselineRecord CaptureTreeBaseline(string targetDir)
    {
        using var operation = EnterOperation();
        return TreeBaselines.Capture(targetDir);
    }

    /// <summary>Compares the target with its pristine snapshot and names the owning package.</summary>
    public TreeBaselineDiff VerifyTreeBaseline(string targetDir)
    {
        using var operation = EnterOperation();
        var owners = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (ModRecord mod in SnapshotMods().Where(mod => mod.Installed))
        {
            foreach (InstalledFile file in mod.InstalledFiles)
            {
                owners.TryAdd(file.Destination.Replace('\\', '/'), mod.Name);
            }
        }

        return TreeBaselines.Verify(targetDir, owners);
    }

    public void RemoveTreeBaseline(string targetDir)
    {
        using var operation = EnterOperation();
        TreeBaselines.Remove(targetDir);
    }

    /// <summary>
    /// Reverses the single last reversible action. Anything it would clobber is itself moved to
    /// trash or restored from a snapshot, so undo does not destroy data.
    /// </summary>
    public UndoOutcome UndoLast()
    {
        using var operation = EnterOperation();
        using var suppression = SuppressUndo();

        UndoRecord? record = Undo.Last;
        if (record is null)
        {
            return new UndoOutcome(false, "", "There is nothing to undo.");
        }

        try
        {
            switch (record.Kind)
            {
                case UndoKinds.Remove:
                    UndoRemove(record);
                    break;
                case UndoKinds.ClearHistory:
                    UndoClearHistory(record);
                    break;
                case UndoKinds.Repair:
                    UndoRepair(record);
                    break;
                case UndoKinds.Compact:
                    UndoCompact(record);
                    break;
                case UndoKinds.Deploy:
                    UndoDeploy(record);
                    break;
                case UndoKinds.Unload:
                    UndoUnload(record);
                    break;
                case UndoKinds.Replace:
                    UndoReplace(record);
                    break;
                case UndoKinds.DeploySet:
                    UndoDeploySet(record);
                    break;
                case UndoKinds.RemoveProfile:
                    UndoRemoveProfile(record);
                    break;
                case UndoKinds.RemoveScriptSet:
                    UndoRemoveScriptSet(record);
                    break;
                case UndoKinds.ProfileSwitch:
                    UndoProfileSwitch(record);
                    break;
                default:
                    return new UndoOutcome(false, record.Kind, $"Cannot undo '{record.Kind}'.");
            }
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or InvalidOperationException
                or PackageException or System.Text.Json.JsonException or System.ArgumentException)
        {
            AppLog.Error($"Undo of '{record.Label}' failed.", exception);
            return new UndoOutcome(false, record.Kind, "Undo failed: " + exception.Message);
        }

        string label = record.Label;
        string kind = record.Kind;
        Undo.Clear();
        // Undoing a cleared log restores the exact prior entries; don't append to a just-restored log.
        if (kind != UndoKinds.ClearHistory)
        {
            AddHistory("Undone", label, kind);
        }

        AppLog.Info($"Undid {kind}: {label}.");
        return new UndoOutcome(true, kind, "Undone: " + label);
    }

    private void UndoRemove(UndoRecord record)
    {
        ModRecord? restored = Deserialize<ModRecord>(record.RestoreModJson);
        if (restored is null)
        {
            throw new InvalidOperationException("The removed package record could not be read.");
        }

        // Restore the archive first so the record always has its bytes again.
        RestoreTrashedFile(record.TrashIds, ModsDir, restored.Package ?? "");
        if (record.TrashIds.Count > 0 && !string.IsNullOrWhiteSpace(restored.Package))
        {
            string expected = Paths.ResolveWithin(ModsDir, Paths.SafeRelative(restored.Package));
            if (!File.Exists(expected))
            {
                // Refuse to restore a record whose archive was emptied from the bin: a package
                // record without its bytes would fail later in a confusing way.
                throw new InvalidOperationException(
                    "The removed package archive is no longer in the recycle bin; restore it there first.");
            }
        }

        lock (_stateGate)
        {
            if (Store.Current.Mods.All(candidate => candidate.Id != restored.Id))
            {
                Store.Current.Mods.Add(restored);
            }

            foreach (FileOverride overrideEntry in DeserializeList<FileOverride>(record.RestoreOverridesJson))
            {
                Store.Current.FileOverrides.Add(overrideEntry);
            }

            Store.Save();
        }

        Cache.Invalidate(Path.Combine(ModsDir, restored.Package ?? ""));
    }

    private void RestoreTrashedFile(List<string> trashIds, string root, string relativeDestination)
    {
        if (string.IsNullOrWhiteSpace(relativeDestination))
        {
            return;
        }

        string destination = Paths.ResolveWithin(root, Paths.SafeRelative(relativeDestination));
        foreach (string id in trashIds)
        {
            TrashEntry? entry = Trash.List().FirstOrDefault(candidate =>
                string.Equals(candidate.Id, id, StringComparison.Ordinal));
            if (entry is null || entry.IsDirectory)
            {
                continue;
            }

            if (File.Exists(destination))
            {
                continue;
            }

            Trash.RestoreTo(entry, destination);
            return;
        }
    }

    private void UndoClearHistory(UndoRecord record)
    {
        HistoryDatabase restored = Deserialize<HistoryDatabase>(record.RestoreHistoryJson)
            ?? new HistoryDatabase();

        // Restore moved archives back under data/history.
        foreach (string id in record.TrashIds)
        {
            TrashEntry? entry = Trash.List().FirstOrDefault(candidate =>
                string.Equals(candidate.Id, id, StringComparison.Ordinal));
            if (entry is null || !entry.IsDirectory)
            {
                continue;
            }

            if (Directory.Exists(HistoryDir) && Directory.EnumerateFileSystemEntries(HistoryDir).Any())
            {
                break;
            }

            Trash.RestoreTo(entry, HistoryDir);
        }

        History.Current.Entries = restored.Entries;
        History.Save();
    }

    private void UndoRepair(UndoRecord record)
    {
        string root = record.TargetDir;
        ModRecord? mod = Get(record.ModId);

        foreach (UndoFile file in record.Files)
        {
            if (string.IsNullOrWhiteSpace(root))
            {
                continue;
            }

            string relative = Path.GetRelativePath(root, file.Destination);
            string destination;
            try
            {
                destination = Paths.ResolveWithin(root, relative);
            }
            catch (PackageException)
            {
                continue;
            }

            if (file.Existed)
            {
                if (File.Exists(file.Snapshot))
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                    File.Copy(file.Snapshot, destination, true);
                }
            }
            else if (File.Exists(destination))
            {
                File.Delete(destination);
            }

            if (mod is not null && !string.IsNullOrEmpty(file.PriorInstalledHash))
            {
                string normalized = NormalizeRelative(relative);
                InstalledFile? installed = mod.InstalledFiles.FirstOrDefault(candidate =>
                    string.Equals(NormalizeRelative(candidate.Destination), normalized, StringComparison.OrdinalIgnoreCase));
                if (installed is not null)
                {
                    installed.InstalledHash = file.PriorInstalledHash!;
                }
            }
        }

        if (mod is not null)
        {
            Store.Save();
            Baselines.UpdateDeployedHashes(mod.Id, mod.InstalledFiles, record.TargetDir);
        }
    }

    private void UndoCompact(UndoRecord record)
    {
        foreach (UndoFile file in record.Files)
        {
            string canonical = file.Snapshot;
            string duplicate = file.Destination;
            if (!File.Exists(canonical) || !File.Exists(duplicate))
            {
                continue;
            }

            // Copy the shared bytes to a fresh file, then move it over the hard link. Editing the
            // restored duplicate no longer edits its former twin.
            string staging = duplicate + ".undo-" + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var input = new FileStream(canonical, FileMode.Open, FileAccess.Read, FileShare.Read))
                using (var output = new FileStream(staging, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    input.CopyTo(output);
                    output.Flush(true);
                }

                File.Move(staging, duplicate, true);
            }
            finally
            {
                TryDelete(staging);
            }
        }
    }

    private void UndoDeploy(UndoRecord record)
    {
        ModRecord? mod = Get(record.ModId);
        if (mod is not null && mod.Installed && !string.IsNullOrWhiteSpace(record.TargetDir))
        {
            Uninstall(mod, record.TargetDir);
        }
    }

    private void UndoDeploySet(UndoRecord record)
    {
        foreach (string id in record.ModIds)
        {
            ModRecord? mod = Get(id);
            if (mod is not null && mod.Installed && !string.IsNullOrWhiteSpace(record.TargetDir))
            {
                Uninstall(mod, record.TargetDir);
            }
        }
    }

    private void UndoProfileSwitch(UndoRecord record)
    {
        string root = record.TargetDir;
        if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
        {
            throw new InvalidOperationException("The target folder for this profile switch is gone.");
        }

        foreach (string id in record.ModIds)
        {
            ModRecord? deployed = Get(id);
            if (deployed is not null && deployed.Installed)
            {
                Uninstall(deployed, root);
            }
        }

        foreach (string id in record.RestoreInstalledIds)
        {
            ModRecord? mod = Get(id);
            if (mod is null || mod.Installed)
            {
                continue;
            }

            bool enabled = mod.Enabled;
            mod.Enabled = true;
            try
            {
                InstallCore(mod, root, reuse: null, preflight: null);
            }
            finally
            {
                mod.Enabled = enabled;
            }
        }
    }

    private void UndoUnload(UndoRecord record)
    {
        ModRecord? mod = Get(record.ModId);
        if (mod is null || mod.Installed || string.IsNullOrWhiteSpace(record.TargetDir))
        {
            return;
        }

        bool enabled = mod.Enabled;
        mod.Enabled = true;
        try
        {
            InstallCore(mod, record.TargetDir, reuse: null, preflight: null);
        }
        finally
        {
            mod.Enabled = enabled;
        }
    }

    private void UndoReplace(UndoRecord record)
    {
        string root = record.TargetDir;

        // Undo deployment first so the old package can be redeployed cleanly.
        ModRecord? replacement = Get(record.ReplacementId);
        if (replacement is not null)
        {
            if (replacement.Installed && !string.IsNullOrWhiteSpace(root))
            {
                Uninstall(replacement, root);
            }

            lock (_stateGate)
            {
                Store.Current.Mods.RemoveAll(candidate =>
                    string.Equals(candidate.Id, replacement.Id, StringComparison.Ordinal));
                Store.Current.FileOverrides.RemoveAll(overrideEntry =>
                    string.Equals(overrideEntry.WinnerId, replacement.Id, StringComparison.Ordinal));
                Store.Save();
            }

            // Move the replacement archive aside so it can be cleaned up without destroying data.
            string replacementPackage = Path.Combine(ModsDir, replacement.Package);
            if (File.Exists(replacementPackage))
            {
                try
                {
                    Trash.MoveFile("package", $"Removed replacement {replacement.Name}", replacementPackage, replacementPackage);
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    AppLog.Warn($"The replacement archive could not be moved to trash: {exception.Message}");
                }
            }

            Cache.Invalidate(replacementPackage);
            Baselines.Remove(replacement.Id);
        }

        ModRecord? restored = Deserialize<ModRecord>(record.RestoreModJson);
        if (restored is null)
        {
            throw new InvalidOperationException("The previous package record could not be read.");
        }

        // Put the old archive back in the library.
        if (!string.IsNullOrWhiteSpace(record.RestoreArchive) && !string.IsNullOrWhiteSpace(record.OriginalPackage))
        {
            string source;
            try
            {
                source = Paths.ResolveWithin(HistoryDir, record.RestoreArchive!);
            }
            catch (PackageException)
            {
                source = "";
            }

            string destination = Paths.ResolveWithin(ModsDir, Paths.SafeRelative(record.OriginalPackage!));
            if (!string.IsNullOrEmpty(source) && File.Exists(source) && !File.Exists(destination))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                File.Move(source, destination);
            }
        }

        restored.Installed = false;
        restored.InstalledFiles = new List<InstalledFile>();
        restored.InstallId = null;
        restored.LoadedAt = null;

        lock (_stateGate)
        {
            if (Store.Current.Mods.All(candidate => candidate.Id != restored.Id))
            {
                Store.Current.Mods.Add(restored);
            }

            foreach (FileOverride overrideEntry in DeserializeList<FileOverride>(record.RestoreOverridesJson))
            {
                Store.Current.FileOverrides.Add(overrideEntry);
            }

            Store.Save();
        }

        Cache.Invalidate(Path.Combine(ModsDir, restored.Package));
        Baselines.Remove(restored.Id);

        if (record.WasInstalled && !string.IsNullOrWhiteSpace(root))
        {
            bool enabled = restored.Enabled;
            restored.Enabled = true;
            try
            {
                InstallCore(restored, root, reuse: null, preflight: null);
            }
            finally
            {
                restored.Enabled = enabled;
            }
        }
    }

    private void UndoRemoveProfile(UndoRecord record)
    {
        if (Profiles is null)
        {
            throw new InvalidOperationException("Profiles are not available in this data root.");
        }

        ModProfile? restored = Deserialize<ModProfile>(record.RestoreModJson);
        if (restored is null)
        {
            throw new InvalidOperationException("The deleted profile could not be read.");
        }

        if (Profiles.Current.Profiles.All(candidate => candidate.Id != restored.Id))
        {
            Profiles.Current.Profiles.Add(restored);
        }

        Profiles.Save();
    }

    private void UndoRemoveScriptSet(UndoRecord record)
    {
        ScriptSet? restored = Deserialize<ScriptSet>(record.RestoreModJson);
        if (restored is null)
        {
            throw new InvalidOperationException("The deleted script set could not be read.");
        }

        if (ScriptSetStore.Current.Sets.All(saved =>
                !string.Equals(saved.Name, restored.Name, StringComparison.OrdinalIgnoreCase)))
        {
            ScriptSetStore.Current.Sets.Add(restored);
        }

        ScriptSetStore.Save();
    }

    private static void ApplyBudget(LoadSummary summary, TimeSpan elapsed, int total, long bytesProcessed)
    {
        PerformanceBudget budget = PerformanceBudget.Default;
        var measure = new PerformanceMeasure(
            "Deploy package set",
            elapsed,
            BytesProcessed: bytesProcessed,
            FilesProcessed: total,
            budget.DeployTimeout);
        BudgetCheck check = PerformanceBudgetChecker.Check(measure, budget.MaxDeployedBytes, budget.MaxFilesPerOperation);
        summary.BudgetWarnings.AddRange(check.Exceeded);
    }

    private static string NormalizeRelative(string path) =>
        path.Replace('\\', '/').TrimEnd('/').Trim();

    private static T? Deserialize<T>(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return default;
        }

        return System.Text.Json.JsonSerializer.Deserialize<T>(json, SafetyJson.Options);
    }

    private static List<T> DeserializeList<T>(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return new List<T>();
        }

        return System.Text.Json.JsonSerializer.Deserialize<List<T>>(json, SafetyJson.Options) ?? new List<T>();
    }

    // ------------------------------------------------------------------ history
    private void AddHistory(string action, string mod, string detail = "") =>
        AddHistory(action, mod, detail, null);

    private void AddHistory(string action, string mod, string detail, DeploymentSnapshot? previous)
    {
        var entries = History.Current.Entries;
        entries.Insert(0, new HistoryEntry
        {
            Id = Guid.NewGuid().ToString("N"),
            Time = DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
            Action = action,
            Mod = mod,
            Detail = detail,
            ModId = previous?.ModId ?? "",
            PreviousInstalled = previous?.Installed ?? false,
            PreviousPackage = previous?.Package,
            PreviousHash = previous?.Hash,
            PreviousArchive = previous?.Archive,
        });
        if (entries.Count > 500)
        {
            foreach (HistoryEntry dropped in entries.Skip(500))
            {
                TryDeleteHistoryArchive(dropped.PreviousArchive);
            }

            entries.RemoveRange(500, entries.Count - 500);
        }

        TrimHistoryArchives();
        History.Save();
    }

    private static string? Text(JsonNode? node) => node switch
    {
        null => null,
        JsonValue value => value.GetValueKind() == JsonValueKind.String ? value.GetValue<string>() : value.ToJsonString(),
        _ => null,
    };
}
