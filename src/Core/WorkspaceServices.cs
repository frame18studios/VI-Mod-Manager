using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using ViModManager.Models;

namespace ViModManager.Core;

/// <summary>Result of a local package integrity check. It contains no network or upload step.</summary>
public sealed record PackageVerification(bool Matches, string Message);

public interface ILibraryService
{
    IReadOnlyList<ModRecord> List();
    IReadOnlyList<ModRecord> LoadOrder();
    ModRecord? Get(string? id);
    JsonObject? ManifestFor(ModRecord mod);
    IReadOnlyList<PackageFile> FilesFor(ModRecord mod);
    IReadOnlyList<FileGroup> GroupsFor(ModRecord mod);
    FomodModule? FomodFor(ModRecord mod);
    IReadOnlyList<string> FomodNotesFor(ModRecord mod);
    void SelectFileGroups(ModRecord mod, IReadOnlyCollection<string> ids);
    IReadOnlyList<ConflictNode> ConflictTree();
    void SetFileOverride(string destination, string winnerId);
    void ClearFileOverride(string destination);
    IReadOnlyList<PackageDuplicateGroup> AnalyzePackageDuplicates();
    PackageCompactResult CompactPackageDuplicates();
    ScriptScanResult ScanScripts(string? folder);
    void SetScriptEnabled(string folder, string relativePath, bool enabled);
    IReadOnlyList<ScriptSet> ListScriptSets();
    ScriptSet SaveScriptSet(string name, string? folder);
    ScriptSetResult ApplyScriptSet(ScriptSet set, string? folder);
    void DeleteScriptSet(ScriptSet set);
    Task<(ModRecord Record, PackageContents Info)> ImportAsync(string path, PackageSource? source = null);
    void Toggle(ModRecord mod, bool enabled);
    void Rename(ModRecord mod, string name);
    bool Move(ModRecord mod, int delta);
    bool MoveTo(ModRecord mod, int target);
    void Remove(ModRecord mod);
    IReadOnlyList<Conflict> Conflicts();
    string DeployableSummary(ModRecord mod);
}

/// <summary>Trash, one-step undo, and baseline-drift inspection for reversible actions.</summary>
public interface ISafetyService
{
    string? UndoLabel { get; }
    string? UndoKind { get; }
    UndoOutcome UndoLast();
    IReadOnlyList<TrashEntry> ListTrash();
    void RestoreTrash(TrashEntry entry);
    void DeleteTrash(TrashEntry entry);
    void EmptyTrash();
    BaselineDrift BaselineDrift(ModRecord mod, string targetDir);
    IReadOnlyList<BaselineRecord> ListBaselines();

    /// <summary>Build a local-only diagnostics bundle; nothing is uploaded.</summary>
    DiagnosticBundleResult CreateDiagnosticBundle();
}

public interface IDeploymentService
{
    string? RecoveryWarning { get; }
    bool HasCorruptJournal { get; }
    void AcknowledgeCorruptJournal();
    DeploymentPlan Plan(ModRecord mod, string targetDir);
    List<(ModRecord Mod, DeploymentPlan Plan)> PlanAll(string targetDir);
    Task<int> DeployAsync(ModRecord mod, string targetDir);
    Task<LoadOutcome> DeploySelectedAsync(ModRecord mod, string targetDir);
    Task<LoadSummary> DeployAllAsync(string targetDir, IProgress<OperationProgress>? progress = null);
    Task<int> UnloadAsync(ModRecord mod, string targetDir);
    Task<string> ApplyConfigAsync(ModRecord mod, string targetDir);
    Task<PackageVerification> VerifyAsync(ModRecord mod);
    Task<DeploymentAudit> AuditAsync(ModRecord mod, string targetDir);
    Task<int> RepairAsync(ModRecord mod, string targetDir);
    Task<ModRecord> ReplaceAsync(ModRecord mod, string packagePath, string? targetDir);
    TargetFolderInfo InspectTarget(string? folder);
    string OpaqueAdaptersDir { get; }
    OpaqueAdapterCatalog LoadOpaqueAdapters();
    OpaqueContainerScan ScanOpaqueContainers(string? folder);
    string ExportOpaqueManifest(string path, OpaqueContainerScan scan);
}

public interface IConfigurationService
{
    IReadOnlyList<ConfigField> SchemaFor(ModRecord mod);
    IReadOnlyDictionary<string, string> ValuesFor(ModRecord mod);
    void Save(ModRecord mod, IReadOnlyDictionary<string, string> values);
    void Reset(ModRecord mod);
}

public interface IProfileService
{
    IReadOnlyList<ModProfile> List();
    ModProfile Save(string name);
    int Apply(ModProfile profile, string? targetDir = null);
    ProfileSwitchResult SwitchProfile(ModProfile profile, string? targetDir);
    ModpackDocument BuildModpack(string name, ModProfile? profile);
    ModpackApplyResult ApplyModpack(ModpackDocument document);
    void Rename(ModProfile profile, string name);
    void Delete(ModProfile profile);
}

/// <summary>
/// Small, focused seams over the existing core engine. They keep the UI from reaching directly
/// into deployment details while avoiding a risky rewrite of the tested ModManager implementation.
/// </summary>
public sealed class WorkspaceServices
{
    private readonly Lazy<GameIntegration> _game = null!;
    private readonly GameSessionStore? _sessions;
    private readonly GameBuildStore? _builds;

    public WorkspaceServices(
        ModManager manager,
        TargetAdapterRegistry? targets = null,
        string? opaqueAdaptersDir = null,
        AppSettings? settings = null,
        GameSessionStore? gameSessions = null,
        GameBuildStore? gameBuilds = null)
    {
        Manager = manager ?? throw new ArgumentNullException(nameof(manager));
        Targets = targets ?? new TargetAdapterRegistry();
        string adaptersDir = opaqueAdaptersDir
            ?? Path.Combine(Path.GetDirectoryName(manager.ModsDir) ?? AppContext.BaseDirectory, "adapters");
        Library = new LibraryService(manager);
        Deployment = new DeploymentService(manager, Targets, adaptersDir);
        Configuration = new ConfigurationService(manager);
        Profiles = new ProfileService(manager);
        Safety = new SafetyService(manager, settings);
        ModUpdates = new ModUpdateService(manager);
        _sessions = gameSessions;
        _builds = gameBuilds;
        _game = new Lazy<GameIntegration>(() => new GameIntegration(sessions: gameSessions));
    }

    /// <summary>Darner/ASI loader install and status; created on first use.</summary>
    public GameIntegration Game => _game.Value;

    /// <summary>Local session history for loader changes (may be null in a bare test setup).</summary>
    public GameSessionStore? GameSessions => _sessions;

    /// <summary>Local game-build label matrix (may be null in a bare test setup).</summary>
    public GameBuildStore? GameBuilds => _builds;

    public ModManager Manager { get; }
    public TargetAdapterRegistry Targets { get; }
    public ILibraryService Library { get; }
    public IDeploymentService Deployment { get; }
    public IConfigurationService Configuration { get; }
    public IProfileService Profiles { get; }
    public ISafetyService Safety { get; }
    public ModUpdateService ModUpdates { get; }
}

internal sealed class LibraryService : ILibraryService
{
    private readonly ModManager _manager;
    public LibraryService(ModManager manager) => _manager = manager;

    public IReadOnlyList<ModRecord> List() => _manager.ListMods();
    public IReadOnlyList<ModRecord> LoadOrder() => _manager.LoadOrder();
    public ModRecord? Get(string? id) => _manager.Get(id);
    public JsonObject? ManifestFor(ModRecord mod) => _manager.ManifestFor(mod);
    public IReadOnlyList<PackageFile> FilesFor(ModRecord mod) => _manager.FilesFor(mod);
    public IReadOnlyList<FileGroup> GroupsFor(ModRecord mod) => _manager.GroupsFor(mod);
    public FomodModule? FomodFor(ModRecord mod) => _manager.FomodFor(mod);
    public IReadOnlyList<string> FomodNotesFor(ModRecord mod) => _manager.FomodNotesFor(mod);
    public void SelectFileGroups(ModRecord mod, IReadOnlyCollection<string> ids) => _manager.SelectFileGroups(mod, ids);
    public IReadOnlyList<ConflictNode> ConflictTree() => _manager.ConflictTree();
    public void SetFileOverride(string destination, string winnerId) => _manager.SetFileOverride(destination, winnerId);
    public void ClearFileOverride(string destination) => _manager.ClearFileOverride(destination);
    public IReadOnlyList<PackageDuplicateGroup> AnalyzePackageDuplicates() => _manager.AnalyzePackageDuplicates();
    public PackageCompactResult CompactPackageDuplicates() => _manager.CompactPackageDuplicates();
    public ScriptScanResult ScanScripts(string? folder) => _manager.ScanScripts(folder);
    public void SetScriptEnabled(string folder, string relativePath, bool enabled) =>
        _manager.SetScriptEnabled(folder, relativePath, enabled);
    public IReadOnlyList<ScriptSet> ListScriptSets() => _manager.ListScriptSets();
    public ScriptSet SaveScriptSet(string name, string? folder) => _manager.SaveScriptSet(name, folder ?? "");
    public ScriptSetResult ApplyScriptSet(ScriptSet set, string? folder) => _manager.ApplyScriptSet(set, folder ?? "");
    public void DeleteScriptSet(ScriptSet set) => _manager.DeleteScriptSet(set);
    public Task<(ModRecord Record, PackageContents Info)> ImportAsync(string path, PackageSource? source = null) =>
        _manager.ImportPackageAsync(path, source);
    public void Toggle(ModRecord mod, bool enabled) => _manager.Toggle(mod, enabled);
    public void Rename(ModRecord mod, string name) => _manager.Rename(mod, name);
    public bool Move(ModRecord mod, int delta) => _manager.Move(mod, delta);
    public bool MoveTo(ModRecord mod, int target) => _manager.MoveTo(mod, target);
    public void Remove(ModRecord mod) => _manager.Remove(mod);
    public IReadOnlyList<Conflict> Conflicts() => _manager.Conflicts();
    public string DeployableSummary(ModRecord mod) => _manager.DeployableSummary(mod);
}

internal sealed class DeploymentService : IDeploymentService
{
    private readonly ModManager _manager;
    private readonly TargetAdapterRegistry _targets;
    private readonly string _opaqueAdaptersDir;

    public DeploymentService(ModManager manager, TargetAdapterRegistry targets, string opaqueAdaptersDir)
    {
        _manager = manager;
        _targets = targets;
        _opaqueAdaptersDir = opaqueAdaptersDir;
    }

    public string? RecoveryWarning => _manager.RecoveryWarning;
    public bool HasCorruptJournal => _manager.HasCorruptJournal;
    public void AcknowledgeCorruptJournal() => _manager.AcknowledgeCorruptJournal();
    public DeploymentPlan Plan(ModRecord mod, string targetDir) => _manager.BuildPlan(mod, targetDir);
    public List<(ModRecord Mod, DeploymentPlan Plan)> PlanAll(string targetDir) => _manager.BuildPlanAll(targetDir);
    public Task<int> DeployAsync(ModRecord mod, string targetDir) => _manager.InstallAsync(mod, targetDir);
    public Task<LoadOutcome> DeploySelectedAsync(ModRecord mod, string targetDir) => _manager.LoadModAsync(mod, targetDir);
    public Task<LoadSummary> DeployAllAsync(string targetDir, IProgress<OperationProgress>? progress = null) =>
        _manager.LoadAllAsync(targetDir, progress);
    public Task<int> UnloadAsync(ModRecord mod, string targetDir) => _manager.UninstallAsync(mod, targetDir);
    public Task<string> ApplyConfigAsync(ModRecord mod, string targetDir) => Task.Run(() => _manager.ApplyConfig(mod, targetDir));

    public async Task<PackageVerification> VerifyAsync(ModRecord mod)
    {
        string package = Path.Combine(_manager.ModsDir, mod.Package);
        if (!File.Exists(package))
        {
            return new PackageVerification(false, "The package file is missing.");
        }

        string actual = await Task.Run(() => Hashing.Sha256File(package)).ConfigureAwait(false);
        bool matches = string.Equals(actual, mod.Sha256, StringComparison.OrdinalIgnoreCase);
        return new PackageVerification(
            matches,
            matches
                ? "SHA-256 matches the imported package record."
                : "SHA-256 mismatch. The package changed or became corrupted; re-import it before deploying.");
    }

    public Task<DeploymentAudit> AuditAsync(ModRecord mod, string targetDir) =>
        Task.Run(() => _manager.Audit(mod, targetDir));

    public Task<int> RepairAsync(ModRecord mod, string targetDir) =>
        Task.Run(() => _manager.Repair(mod, targetDir));

    public Task<ModRecord> ReplaceAsync(ModRecord mod, string packagePath, string? targetDir) =>
        Task.Run(() => _manager.ReplacePackage(mod, packagePath, targetDir));

    public TargetFolderInfo InspectTarget(string? folder) => _targets.Resolve(folder).Inspect(folder);
    public string OpaqueAdaptersDir => _opaqueAdaptersDir;
    public OpaqueAdapterCatalog LoadOpaqueAdapters() => OpaqueContainers.LoadAdapters(_opaqueAdaptersDir);
    public OpaqueContainerScan ScanOpaqueContainers(string? folder) =>
        OpaqueContainers.Scan(folder, _opaqueAdaptersDir);
    public string ExportOpaqueManifest(string path, OpaqueContainerScan scan) =>
        OpaqueContainers.Export(path, scan);
}

internal sealed class ConfigurationService : IConfigurationService
{
    private readonly ModManager _manager;
    public ConfigurationService(ModManager manager) => _manager = manager;

    public IReadOnlyList<ConfigField> SchemaFor(ModRecord mod) => _manager.SchemaFor(mod);
    public IReadOnlyDictionary<string, string> ValuesFor(ModRecord mod) => _manager.ConfigValues(mod);
    public void Save(ModRecord mod, IReadOnlyDictionary<string, string> values) => _manager.SaveConfig(mod, values);
    public void Reset(ModRecord mod) => _manager.ResetConfig(mod);
}

internal sealed class ProfileService : IProfileService
{
    private readonly ModManager _manager;
    public ProfileService(ModManager manager) => _manager = manager;

    public IReadOnlyList<ModProfile> List() => _manager.ListProfiles();
    public ModProfile Save(string name) => _manager.SaveProfile(name);
    public int Apply(ModProfile profile, string? targetDir = null) => _manager.ApplyProfile(profile, targetDir);
    public ProfileSwitchResult SwitchProfile(ModProfile profile, string? targetDir) =>
        _manager.SwitchProfile(profile, targetDir);
    public ModpackDocument BuildModpack(string name, ModProfile? profile) => _manager.BuildModpack(name, profile);
    public ModpackApplyResult ApplyModpack(ModpackDocument document) => _manager.ApplyModpack(document);
    public void Rename(ModProfile profile, string name) => _manager.RenameProfile(profile, name);
    public void Delete(ModProfile profile) => _manager.DeleteProfile(profile);
}

internal sealed class SafetyService : ISafetyService
{
    private readonly ModManager _manager;
    private readonly AppSettings? _settings;

    public SafetyService(ModManager manager, AppSettings? settings = null)
    {
        _manager = manager;
        _settings = settings;
    }

    public string? UndoLabel => _manager.UndoLabel;
    public string? UndoKind => _manager.UndoKind;
    public UndoOutcome UndoLast() => _manager.UndoLast();
    public IReadOnlyList<TrashEntry> ListTrash() => _manager.ListTrash();
    public void RestoreTrash(TrashEntry entry) => _manager.RestoreTrash(entry);
    public void DeleteTrash(TrashEntry entry) => _manager.DeleteTrash(entry);
    public void EmptyTrash() => _manager.EmptyTrash();
    public BaselineDrift BaselineDrift(ModRecord mod, string targetDir) => _manager.DetectBaselineDrift(mod, targetDir);
    public IReadOnlyList<BaselineRecord> ListBaselines() => _manager.ListBaselines();

    public DiagnosticBundleResult CreateDiagnosticBundle() =>
        DiagnosticBundle.Create(
            _manager.DataDir,
            ViModManager.AppInfo.Version,
            dataRoot: Path.GetDirectoryName(_manager.DataDir) ?? _manager.DataDir,
            settings: _settings,
            manager: _manager,
            gameFolder: _settings?.TargetPath);
}
