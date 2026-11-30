using System.Collections.Generic;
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

    public Task<LoadSummary> DeployAllAsync(string targetDir) =>
        Services.Deployment.DeployAllAsync(targetDir);

    public Task<int> UnloadAsync(ModRecord mod, string targetDir) =>
        Services.Deployment.UnloadAsync(mod, targetDir);

    public Task<string> WriteConfigAsync(ModRecord mod, string targetDir) =>
        Services.Deployment.ApplyConfigAsync(mod, targetDir);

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
    public ModpackDocument BuildModpack(string name, ModProfile? profile) =>
        Services.Profiles.BuildModpack(name, profile);
    public ModpackApplyResult ApplyModpack(ModpackDocument document) =>
        Services.Profiles.ApplyModpack(document);
    public void RenameProfile(ModProfile profile, string name) => Services.Profiles.Rename(profile, name);
    public void DeleteProfile(ModProfile profile) => Services.Profiles.Delete(profile);
    public void ClearHistory() => Services.Manager.ClearHistory();
}
