using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using ViModManager.Core;
using ViModManager.Models;

namespace ViModManager.ViewModels;

/// <summary>
/// UI-agnostic seam for the main window. It exposes operations, not dialogs or controls, so the
/// core can be exercised in tests without launching Avalonia.
/// </summary>
public sealed class MainViewModel
{
    public MainViewModel(WorkspaceServices services)
    {
        Services = services;
    }

    public WorkspaceServices Services { get; }
    public IReadOnlyList<ModRecord> Mods => Services.Library.List();
    public IReadOnlyList<ModRecord> LoadOrder => Services.Library.LoadOrder();
    public string? RecoveryWarning => Services.Deployment.RecoveryWarning;
    public bool HasCorruptJournal => Services.Deployment.HasCorruptJournal;

    public void AcknowledgeCorruptJournal() => Services.Deployment.AcknowledgeCorruptJournal();

    public DeploymentPlan BuildPlan(ModRecord mod, string targetDir) =>
        Services.Deployment.Plan(mod, targetDir);

    public IReadOnlyList<(ModRecord Mod, DeploymentPlan Plan)> BuildPlanAll(string targetDir) =>
        Services.Deployment.PlanAll(targetDir);

    public ModRecord? Get(string? id) => Services.Library.Get(id);
    public JsonObject? ManifestFor(ModRecord mod) => Services.Library.ManifestFor(mod);
    public IReadOnlyList<string> RequirementWarnings(ModRecord mod) =>
        ManifestRequirements.Warnings(ManifestFor(mod), mod, Mods);
    public IReadOnlyList<PackageFile> FilesFor(ModRecord mod) => Services.Library.FilesFor(mod);
    public IReadOnlyList<FileGroup> GroupsFor(ModRecord mod) => Services.Library.GroupsFor(mod);
    public FomodModule? FomodFor(ModRecord mod) => Services.Library.FomodFor(mod);
    public IReadOnlyList<string> FomodNotesFor(ModRecord mod) => Services.Library.FomodNotesFor(mod);
    public void SelectFileGroups(ModRecord mod, IReadOnlyCollection<string> ids) =>
        Services.Library.SelectFileGroups(mod, ids);
    public IReadOnlyList<ConflictNode> ConflictTree() => Services.Library.ConflictTree();
    public void SetFileOverride(string destination, string winnerId) =>
        Services.Library.SetFileOverride(destination, winnerId);
    public void ClearFileOverride(string destination) => Services.Library.ClearFileOverride(destination);
    public IReadOnlyList<PackageDuplicateGroup> AnalyzePackageDuplicates() =>
        Services.Library.AnalyzePackageDuplicates();
    public PackageCompactResult CompactPackageDuplicates() => Services.Library.CompactPackageDuplicates();
    public ScriptScanResult ScanScripts(string? folder) => Services.Library.ScanScripts(folder);
    public void SetScriptEnabled(string folder, string relativePath, bool enabled) =>
        Services.Library.SetScriptEnabled(folder, relativePath, enabled);
    public IReadOnlyList<ScriptSet> ScriptSets() => Services.Library.ListScriptSets();
    public ScriptSet SaveScriptSet(string name, string? folder) =>
        Services.Library.SaveScriptSet(name, folder);
    public ScriptSetResult ApplyScriptSet(ScriptSet set, string? folder) =>
        Services.Library.ApplyScriptSet(set, folder);
    public void DeleteScriptSet(ScriptSet set) => Services.Library.DeleteScriptSet(set);

    public Task<(ModRecord Record, PackageContents Info)> ImportAsync(string path, PackageSource? source = null) =>
        Services.Library.ImportAsync(path, source);

    public Task<int> DeployAsync(ModRecord mod, string targetDir) =>
        Services.Deployment.DeployAsync(mod, targetDir);

    public Task<LoadOutcome> DeploySelectedAsync(ModRecord mod, string targetDir) =>
        Services.Deployment.DeploySelectedAsync(mod, targetDir);

    public Task<LoadSummary> DeployAllAsync(string targetDir, IProgress<OperationProgress>? progress = null) =>
        Services.Deployment.DeployAllAsync(targetDir, progress);

    public Task<int> UnloadAsync(ModRecord mod, string targetDir) =>
        Services.Deployment.UnloadAsync(mod, targetDir);

    public Task<PackageVerification> VerifyAsync(ModRecord mod) =>
        Services.Deployment.VerifyAsync(mod);

    public Task<DeploymentAudit> AuditAsync(ModRecord mod, string targetDir) =>
        Services.Deployment.AuditAsync(mod, targetDir);

    public Task<int> RepairAsync(ModRecord mod, string targetDir) =>
        Services.Deployment.RepairAsync(mod, targetDir);

    public Task<ModRecord> ReplaceAsync(ModRecord mod, string packagePath, string? targetDir) =>
        Services.Deployment.ReplaceAsync(mod, packagePath, targetDir);

    public TargetFolderInfo InspectTarget(string? folder) =>
        Services.Deployment.InspectTarget(folder);

    public string OpaqueAdaptersDirectory => Services.Deployment.OpaqueAdaptersDir;
    public OpaqueAdapterCatalog LoadOpaqueAdapters() => Services.Deployment.LoadOpaqueAdapters();
    public OpaqueContainerScan ScanOpaqueContainers(string? folder) =>
        Services.Deployment.ScanOpaqueContainers(folder);
    public string ExportOpaqueManifest(string path, OpaqueContainerScan scan) =>
        Services.Deployment.ExportOpaqueManifest(path, scan);

    public void Toggle(ModRecord mod, bool enabled) => Services.Library.Toggle(mod, enabled);
    public void Rename(ModRecord mod, string name) => Services.Library.Rename(mod, name);
    public void SetSourceUrl(ModRecord mod, string url) => Services.Manager.SetSourceUrl(mod, url);
    public bool Move(ModRecord mod, int delta) => Services.Library.Move(mod, delta);
    public bool MoveTo(ModRecord mod, int target) => Services.Library.MoveTo(mod, target);
    public void Remove(ModRecord mod) => Services.Library.Remove(mod);
    public IReadOnlyList<Conflict> Conflicts() => Services.Library.Conflicts();
    public string DeployableSummary(ModRecord mod) => Services.Library.DeployableSummary(mod);

    public IReadOnlyList<ConfigField> SchemaFor(ModRecord mod) => Services.Configuration.SchemaFor(mod);
    public IReadOnlyDictionary<string, string> ValuesFor(ModRecord mod) => Services.Configuration.ValuesFor(mod);
    public IReadOnlyDictionary<string, string> ConfigValues(ModRecord mod) => Services.Configuration.ValuesFor(mod);
    public void SaveValues(ModRecord mod, IReadOnlyDictionary<string, string> values) =>
        Services.Configuration.Save(mod, values);
    public void ResetValues(ModRecord mod) => Services.Configuration.Reset(mod);

    public IReadOnlyList<ModProfile> Profiles() => Services.Profiles.List();
    public ModProfile SaveProfile(string name) => Services.Profiles.Save(name);
    public int ApplyProfile(ModProfile profile, string? targetDir = null) =>
        Services.Profiles.Apply(profile, targetDir);
    public ProfileSwitchResult SwitchProfile(ModProfile profile, string? targetDir) =>
        Services.Profiles.SwitchProfile(profile, targetDir);
    public ModpackDocument BuildModpack(string name, ModProfile? profile) =>
        Services.Profiles.BuildModpack(name, profile);
    public ModpackApplyResult ApplyModpack(ModpackDocument document) =>
        Services.Profiles.ApplyModpack(document);
    public void RenameProfile(ModProfile profile, string name) => Services.Profiles.Rename(profile, name);
    public void DeleteProfile(ModProfile profile) => Services.Profiles.Delete(profile);
    public void ClearHistory() => Services.Manager.ClearHistory();

    // ---- safety: undo, trash, baseline drift ----
    public string? UndoLabel => Services.Safety.UndoLabel;
    public string? UndoKind => Services.Safety.UndoKind;
    public UndoOutcome UndoLast() => Services.Safety.UndoLast();
    public IReadOnlyList<TrashEntry> Trash() => Services.Safety.ListTrash();
    public void RestoreTrash(TrashEntry entry) => Services.Safety.RestoreTrash(entry);
    public void DeleteTrash(TrashEntry entry) => Services.Safety.DeleteTrash(entry);
    public void EmptyTrash() => Services.Safety.EmptyTrash();
    public BaselineDrift BaselineDrift(ModRecord mod, string targetDir) => Services.Safety.BaselineDrift(mod, targetDir);
    public DiagnosticBundleResult CreateDiagnosticBundle() => Services.Safety.CreateDiagnosticBundle();

    // ---- storage, tree baseline, collections, conflict explanations ----
    public IReadOnlyList<ModStorageUsage> ModStorage() => Services.Manager.MeasureModStorage();
    public TreeBaselineRecord? TreeBaselineFor(string targetDir) => Services.Manager.TreeBaselines.Find(targetDir);
    public TreeBaselineRecord CaptureTreeBaseline(string targetDir) => Services.Manager.CaptureTreeBaseline(targetDir);
    public TreeBaselineDiff VerifyTreeBaseline(string targetDir) => Services.Manager.VerifyTreeBaseline(targetDir);
    public void RemoveTreeBaseline(string targetDir) => Services.Manager.RemoveTreeBaseline(targetDir);
    public IReadOnlyList<PatchConflictNode> PatchConflicts() => Services.Manager.PatchConflicts();
    public ConflictExplanation ExplainConflict(ConflictNode node) => ConflictExplainer.Explain(node, Services.Manager);
    public ConflictExplanation ExplainPatchConflict(PatchConflictNode node) =>
        ConflictExplainer.ExplainPatch(node, Services.Manager);
    public CollectionResolution ResolveCollection(ModpackDocument document, string folder) =>
        CollectionResolver.Resolve(document, folder);
    public CollectionInstallResult InstallCollection(ModpackDocument document, string folder) =>
        CollectionResolver.Install(Services.Manager, document, folder);

    // ---- compatibility layer and ASI loader ----
    public GameDetection DetectGame(string? folder) => Services.Game.Detect(folder);
    public AsiLoaderStatus GameLoaderStatus(string? folder) => Services.Game.Inspect(folder);
    public AsiLoaderInstallResult InstallGameLoader(string folder, AsiLoadMode mode) =>
        Services.Game.Install(folder, mode);
    public AsiLoaderRemoveResult RemoveGameLoader(string folder) => Services.Game.Remove(folder);
    public void SetGameLoaderMode(string folder, AsiLoadMode mode) => Services.Game.SetMode(folder, mode);
    public string GameLoaderLog(string folder, int lines = 40) => Services.Game.ReadLogTail(folder, lines);
    public GamePreflightReport GamePreflight(string? folder, string? launcherPath = null) => Services.Game.PreflightReport(folder, launcherPath);
    public bool GameRunning(string? folder, string? launcherPath = null) => Services.Game.IsGameRunning(folder, launcherPath);
    public GameLaunchResult LaunchGame(string folder, string? launcherPath = null) => Services.Game.Launch(folder, launcherPath);
    public IReadOnlyList<AsiPluginInfo> GamePlugins(string? folder) => Services.Game.ScanPlugins(folder);
    public string? RunningGameFolder() => Services.Game.RunningGameFolder();
    public string? RunningGameExecutable() => Services.Game.RunningGameExecutable();
    public void SetGamePluginEnabled(string folder, string fileName, bool enabled) =>
        Services.Game.SetPluginEnabled(folder, fileName, enabled);
    public AsiLogSummary GameLogSummary(string? folder) => Services.Game.ReadLogSummary(folder);
    public bool GameChangedSinceLastSession(string? folder) => Services.Game.GameChangedSinceLastSession(folder);
    public GameFingerprint? GameFingerprint(string? folder) => Services.Game.Fingerprint(folder);
    public GameBuildRecord? GameBuild(string? folder) => Services.GameBuilds?.Match(GameFingerprint(folder));
    public void LabelGameBuild(string folder, string label)
    {
        GameFingerprint fingerprint = GameFingerprint(folder)
            ?? throw new InvalidOperationException("The game executable could not be identified.");
        Services.GameBuilds?.Record(fingerprint, label);
    }

    public IReadOnlyList<ModGameCompatibility> GameCompatibility(string? folder) =>
        Services.GameBuilds?.Compatibility(Mods, GameBuild(folder)?.Label)
        ?? Array.Empty<ModGameCompatibility>();

    // ---- mod updates (explicit, from a saved source link) ----
    public Task<LinkUpdate> CheckModUpdateAsync(ModRecord mod) => Services.ModUpdates.CheckAsync(mod);

    public Task<ModUpdateResult> UpdateModAsync(
        ModRecord mod,
        string? targetDir,
        IProgress<FetchProgress>? progress = null) =>
        Services.ModUpdates.UpdateAsync(mod, targetDir, progress);
    public DependencyPlan DependencyPlanFor(ModRecord mod) =>
        DependencyResolver.Resolve(new[] { mod }, Mods);
    public AsiConfig GameConfig(string? folder) => Services.Game.ReadConfig(folder);
    public void SaveGameLoaderConfig(string folder, bool safeMode, int delayMs) =>
        Services.Game.SaveConfigSettings(folder, safeMode, delayMs);
    public IReadOnlyList<string> GameLoadOrder(string? folder) => Services.Game.ReadLoadOrder(folder);
    public void SaveGameLoadOrder(string folder, IEnumerable<string> names) =>
        Services.Game.SaveLoadOrder(folder, names);
    public IReadOnlyList<GameSessionRecord> GameSessions(string folder) =>
        Services.GameSessions?.List()
            .Where(record => string.Equals(record.Folder, Path.GetFullPath(folder), StringComparison.OrdinalIgnoreCase))
            .ToList() ?? new List<GameSessionRecord>();
}
