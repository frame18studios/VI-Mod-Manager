using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using ViModManager.Core;
using ViModManager.Models;

namespace ViModManager.Views;

public partial class MainWindow
{
    private async Task ImportAsync()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Import mods or individual files",
            AllowMultiple = true,
            FileTypeFilter = new[]
            {
                new FilePickerFileType("Mods and files")
                {
                    Patterns = new[]
                    {
                        "*.zip", "*.png", "*.jpg", "*.jpeg", "*.dds", "*.tga",
                        "*.fbx", "*.obj", "*.glb", "*.dll", "*.lua", "*.json", "*.ini", "*.bin",
                        "*.pak", "*.rpf", "*.ytd", "*.ydd", "*.yft", "*.ymap", "*.meta", "*.xml",
                        "*.7z", "*.rar",
                    },
                },
                new FilePickerFileType("OIV installer packages (.oiv)")
                {
                    Patterns = new[] { "*.oiv" },
                },
                new FilePickerFileType("ZIP mods") { Patterns = new[] { "*.zip" } },
                new FilePickerFileType("All files") { Patterns = new[] { "*" } },
            },
        });

        if (files.Count == 0)
        {
            return;
        }

        await ImportPathsAsync(files.Select(file => file.TryGetLocalPath()).OfType<string>().ToList());
    }

    private async Task ImportFolderAsync()
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Import unpacked mod folders",
            AllowMultiple = true,
        });

        if (folders.Count == 0)
        {
            return;
        }

        await ImportPathsAsync(folders.Select(folder => folder.TryGetLocalPath()).OfType<string>().ToList());
    }

    /// <summary>
    /// Shows what an import will add before anything is written: per-item file counts, manifest
    /// problems and destinations already provided by deployed mods. Read-only; Cancel is focused.
    /// </summary>
    private async Task<bool> PreviewImportAsync(IReadOnlyList<string> paths)
    {
        if (paths.Count == 0)
        {
            return false;
        }

        var deployed = _viewModel.Mods
            .SelectMany(mod => mod.InstalledFiles)
            .Select(file => file.Destination)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var lines = new List<string>();
        var conflicts = new List<string>();
        int totalFiles = 0;
        foreach (string path in paths.Take(20))
        {
            string display = Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar));
            if (OivPackage.IsOiv(path))
            {
                lines.Add($"{display} · .oiv installer - reviewed after its loose files are translated");
                continue;
            }

            try
            {
                List<PackageFile> files;
                string note = "";
                if (Directory.Exists(path))
                {
                    PackageContents contents = await Task.Run(() => Packages.InspectFolder(path));
                    files = contents.Manifest is null
                        ? (await Task.Run(() => Packages.SafeFolderFiles(path)))
                            .Select(name => new PackageFile(name, name))
                            .ToList()
                        : Packages.Files(contents.Manifest);
                    note = contents.ManifestError is { } folderError ? " · manifest: " + folderError : "";
                }
                else if (Packages.IsZip(path))
                {
                    PackageContents contents = await Task.Run(() => Packages.Inspect(path));
                    files = contents.Manifest is null
                        ? await Task.Run(() => Packages.AutoFiles(path))
                        : Packages.Files(contents.Manifest);
                    note = contents.ManifestError is { } zipError ? " · manifest: " + zipError : "";
                }
                else
                {
                    files = new List<PackageFile> { new(path, Path.GetFileName(path)) };
                }

                try
                {
                    Packages.ValidateDestinations(files);
                }
                catch (PackageException exception)
                {
                    note += " · " + exception.Message;
                }

                totalFiles += files.Count;
                foreach (PackageFile file in files)
                {
                    if (deployed.Contains(file.Destination))
                    {
                        conflicts.Add($"{display}: {file.Destination}");
                    }
                }

                lines.Add($"{display} · {files.Count} file(s){note}");
            }
            catch (Exception exception)
            {
                lines.Add($"{display} · will be reported after import: {exception.Message}");
            }
        }

        if (paths.Count > 20)
        {
            lines.Add($"+{paths.Count - 20} more item(s).");
        }

        string message = $"Import {paths.Count} item(s), {totalFiles} file(s) in total?\n\n"
            + string.Join("\n", lines);
        if (conflicts.Count > 0)
        {
            message += $"\n\n⚠ {conflicts.Count} destination(s) are already provided by deployed mods:\n"
                + string.Join("\n", conflicts.Take(10))
                + (conflicts.Count > 10 ? $"\n+{conflicts.Count - 10} more" : "")
                + "\n\nLoad order decides the winner; you can change it on the Load order page.";
        }

        message += "\n\nNothing is written until you confirm.";
        return await Dialogs.Confirm(this, "Import preview", message, "Import");
    }

    private async Task ImportPathsAsync(IReadOnlyList<string> paths, int attempt = 0, bool preview = true)
    {
        if (preview && !await PreviewImportAsync(paths))
        {
            return;
        }

        int imported = 0;
        ModRecord? last = null;
        var errors = new List<string>();
        var notes = new List<string>();
        var failedPaths = new List<string>();
        BeginBusy(paths.Count == 1 ? "Importing mod…" : $"Importing {paths.Count} items…");
        _busyBar.IsIndeterminate = false;
        _busyBar.Value = 0;
        try
        {
            for (int index = 0; index < paths.Count; index++)
            {
                string path = paths[index];
                string display = Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar));
                _busyText.Text = $"Importing {index + 1}/{paths.Count}: {display}";
                _busyBar.Value = index * 100.0 / paths.Count;

                if (OivPackage.IsOiv(path))
                {
                    OivTranslation translation;
                    try
                    {
                        translation = await Task.Run(() => OivPackage.Translate(path));
                    }
                    catch (Exception exception)
                    {
                        errors.Add($"{display}: {exception.Message}");
                        failedPaths.Add(path);
                        continue;
                    }

                    if (translation.Refusals.Count > 0)
                    {
                        string refused = string.Join(" ", translation.Refusals.Take(4));
                        if (translation.Refusals.Count > 4)
                        {
                            refused += $" (+{translation.Refusals.Count - 4} more)";
                        }

                        string skipNote = $"{display}: skipped {refused}. Archive/text editing is never executed.";
                        if (!translation.HasLooseFiles)
                        {
                            errors.Add(skipNote);
                            continue;
                        }

                        notes.Add(skipNote + $" Importing the {translation.Files.Count} loose file(s) only.");
                    }
                    else if (!translation.HasLooseFiles)
                    {
                        errors.Add($"{display}: the .oiv package has no loose files to import.");
                        continue;
                    }
                }

                try
                {
                    var (record, _) = await _viewModel.ImportAsync(path);
                    last = record;
                    imported++;

                    if (!Settings.EnableNewMods)
                    {
                        _viewModel.Toggle(record, false);
                    }

                    if (Settings.AutoVerifyImport)
                    {
                        PackageVerification verification = await _viewModel.VerifyAsync(record);
                        if (!verification.Matches)
                        {
                            errors.Add($"{display}: {verification.Message}");
                        }
                    }
                }
                catch (Exception exception)
                {
                    errors.Add($"{Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar))}: {exception.Message}");
                    failedPaths.Add(path);
                }
            }
        }
        finally
        {
            EndBusy();
        }

        if (last is not null)
        {
            _selectedModId = last.Id;
        }

        RefreshAll();
        if (last is not null)
        {
            Go(Pages.Library);
        }

        string message = $"Imported {imported} item(s).";
        if (notes.Count > 0)
        {
            message += "\n\nNotes:\n" + string.Join("\n", notes.Take(12));
            if (notes.Count > 12)
            {
                message += $"\n+{notes.Count - 12} more note(s).";
            }
        }

        if (errors.Count > 0)
        {
            message += "\n\nFailed:\n" + string.Join("\n", errors.Take(20));
            if (errors.Count > 20)
            {
                message += $"\n+{errors.Count - 20} more failure(s).";
            }
        }

        string title = errors.Count > 0
            ? "Import finished with problems"
            : notes.Count > 0
                ? "Import complete with notes"
                : "Import complete";
        await Dialogs.Info(this, title, message);

        if (failedPaths.Count > 0 && attempt < 2)
        {
            bool retry = await Dialogs.Confirm(this, "Retry failed imports",
                $"{failedPaths.Count} item(s) could not be imported. Try them again?",
                "Retry");
            if (retry)
            {
                await ImportPathsAsync(failedPaths, attempt + 1, preview: false);
            }
        }
    }

    private async Task<string?> TargetDirOrWarnAsync(bool warn = true)
    {
        string path = _services.Settings.Current.TargetPath.Trim();
        if (path.Length == 0)
        {
            if (warn)
            {
                await Dialogs.Info(this, "Target folder required",
                    "Choose a target folder first. Variables can still be edited without one.");
                Go(Pages.Target);
            }

            return null;
        }

        if (!Directory.Exists(path))
        {
            if (warn)
            {
                await Dialogs.Info(this, "Target folder missing",
                    $"The saved target folder does not exist:\n{path}\n\nPick it again before deploying.");
                Go(Pages.Target);
            }

            return null;
        }

        TargetGuardResult guard = TargetGuard.Check(path);
        if (!guard.Allowed)
        {
            if (warn)
            {
                await Dialogs.Info(this, "Target folder unavailable", guard.Message);
                Go(Pages.Target);
            }

            return null;
        }

        return path;
    }

    private async Task DeploySelectedAsync()
    {
        var mod = _viewModel.Get(_selectedModId);
        if (mod is null)
        {
            return;
        }

        string? targetDir = await TargetDirOrWarnAsync();
        if (targetDir is null)
        {
            return;
        }

        if (!mod.Installed)
        {
            DeploymentPlan plan = _viewModel.BuildPlan(mod, targetDir);
            if (!await Dialogs.DeployPlan(this, $"Deploy {mod.Name}", plan))
            {
                return;
            }
        }

        BeginBusy($"Deploying {mod.Name}…");
        try
        {
            LoadOutcome outcome = await _viewModel.DeploySelectedAsync(mod, targetDir);
            RefreshAll();
            var lines = new List<string> { $"{mod.Name} is now loaded." };
            lines.Add(outcome.ConfigPath is null
                ? "No config file declared — variables stay saved in the app."
                : $"Variables written to {outcome.ConfigPath} in the target folder.");
            await Dialogs.Info(this, "Mod deployed", string.Join("\n", lines));
            NotifyUndoAvailable($"{mod.Name} deployed.");
        }
        catch (Exception exception)
        {
            await Dialogs.Info(this, "Could not load mod", exception.Message);
        }
        finally
        {
            EndBusy();
        }
    }

    private async Task AuditSelectedAsync()
    {
        var mod = _viewModel.Get(_selectedModId);
        if (mod is not { Installed: true })
        {
            await Dialogs.Info(this, "Nothing to check", "Select a deployed mod first.");
            return;
        }

        string? targetDir = await TargetDirOrWarnAsync();
        if (targetDir is null)
        {
            return;
        }

        try
        {
            DeploymentAudit audit = await _viewModel.AuditAsync(mod, targetDir);
            await Dialogs.Info(this, "Deployed files", DescribeAudit(mod, audit));
        }
        catch (Exception exception)
        {
            await Dialogs.Info(this, "Could not check files", exception.Message);
        }
    }

    private static string DescribeAudit(ModRecord mod, DeploymentAudit audit)
    {
        var lines = new List<string>
        {
            $"{audit.Verified} of {audit.Files.Count} file(s) match the package.",
        };
        if (audit.Missing > 0)
        {
            lines.Add($"{audit.Missing} file(s) are missing.");
        }

        if (audit.Modified > 0)
        {
            lines.Add($"{audit.Modified} file(s) changed outside the app.");
        }

        if (audit.Unreadable > 0)
        {
            lines.Add($"{audit.Unreadable} file(s) could not be read.");
        }

        if (audit.OwnedByAnother > 0)
        {
            lines.Add($"{audit.OwnedByAnother} file(s) are currently owned by another package.");
        }

        if (audit.NeedsRepair > 0)
        {
            lines.Add("");
            lines.Add("Repair deployed files re-extracts the missing and changed files from the package.");
        }
        else if (audit.IsClean)
        {
            lines.Add("");
            lines.Add($"{mod.Name} matches its recorded deployment.");
        }

        return string.Join("\n", lines);
    }

    private async Task RepairSelectedAsync()
    {
        var mod = _viewModel.Get(_selectedModId);
        if (mod is not { Installed: true })
        {
            await Dialogs.Info(this, "Nothing to repair", "Select a deployed mod first.");
            return;
        }

        string? targetDir = await TargetDirOrWarnAsync();
        if (targetDir is null)
        {
            return;
        }

        try
        {
            DeploymentAudit audit = await _viewModel.AuditAsync(mod, targetDir);
            if (audit.NeedsRepair == 0)
            {
                await Dialogs.Info(this, "Nothing to repair",
                    "Every deployed file already matches its package bytes.");
                return;
            }

            string message = $"{audit.NeedsRepair} file(s) will be re-extracted from the package. "
                + "Bytes changed outside the app are replaced; the original pre-deployment backups stay untouched.";
            if (!await Dialogs.Confirm(this, "Repair deployed files", message, "Repair"))
            {
                return;
            }

            int repaired;
            BeginBusy($"Repairing {mod.Name}…");
            try
            {
                repaired = await _viewModel.RepairAsync(mod, targetDir);
            }
            finally
            {
                EndBusy();
            }

            RefreshAll();
            await Dialogs.Info(this, "Repair complete", $"{repaired} file(s) restored from the package.");
        }
        catch (Exception exception)
        {
            await Dialogs.Info(this, "Could not repair files", exception.Message);
        }
    }

    private async Task ReplaceSelectedAsync()
    {
        var mod = _viewModel.Get(_selectedModId);
        if (mod is null)
        {
            return;
        }

        string? targetDir = mod.Installed ? await TargetDirOrWarnAsync() : null;
        if (mod.Installed && targetDir is null)
        {
            return;
        }

        try
        {
            var picked = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = $"Replace {mod.Name} with a newer package",
                AllowMultiple = false,
                FileTypeFilter = new[]
                {
                    new FilePickerFileType("ZIP mods") { Patterns = new[] { "*.zip" } },
                    new FilePickerFileType("All files") { Patterns = new[] { "*" } },
                },
            });

            string? path = picked.Count > 0 ? picked[0].TryGetLocalPath() : null;
            if (string.IsNullOrEmpty(path) || !File.Exists(path))
            {
                return;
            }

            string detail = $"\u201c{mod.Name}\u201d will be replaced by {Path.GetFileName(path)}. "
                + "Its load-order position, enabled state and saved values are kept. "
                + (mod.Installed
                    ? "It will be unloaded and the replacement deployed in one step."
                    : "It is not currently deployed.");
            if (!await Dialogs.Confirm(this, "Replace package", detail, "Replace"))
            {
                return;
            }

            BeginBusy($"Replacing {mod.Name}\u2026");
            ModRecord replacement;
            try
            {
                replacement = await _viewModel.ReplaceAsync(mod, path, targetDir);
            }
            finally
            {
                EndBusy();
            }

            _selectedModId = replacement.Id;
            RefreshAll();
            await Dialogs.Info(this, "Mod replaced",
                $"{replacement.Name} {replacement.Version} is in the library"
                + (replacement.Installed ? " and deployed." : "."));
        }
        catch (Exception exception)
        {
            await Dialogs.Info(this, "Could not replace package", exception.Message);
        }
    }

    /// <summary>
    /// True only when a deployed package can actually change a config file. An installed
    /// auto-deploy package has no manifest, so LoadMod would report success without writing
    /// anything; it must not keep "Nothing to deploy" from being shown.
    /// </summary>
    private bool HasConfigDestination(ModRecord mod)
    {
        if (!mod.Installed || !mod.Enabled)
        {
            return false;
        }

        var manifest = _viewModel.ManifestFor(mod);
        return manifest is not null && ModConfig.ConfigDestination(manifest) is not null;
    }

    private async Task LoadAllAsync()
    {
        string? targetDir = await TargetDirOrWarnAsync();
        if (targetDir is null)
        {
            return;
        }

        var plans = _viewModel.BuildPlanAll(targetDir);
        bool configSyncOnly = _viewModel.Mods.Any(HasConfigDestination);
        if (plans.Count == 0 && !configSyncOnly)
        {
            await Dialogs.Info(this, "Nothing to deploy", "No enabled mods with deployable files were found.");
            return;
        }

        if (plans.Count > 0)
        {
            var combined = new DeploymentPlan();
            foreach (var (candidate, candidatePlan) in plans)
            {
                if (!candidatePlan.CanDeploy)
                {
                    combined.Warnings.Add($"{candidate.Name} will be skipped: {string.Join(" ", candidatePlan.Blockers)}");
                    continue;
                }

                combined.Entries.AddRange(candidatePlan.Entries);
                combined.Warnings.AddRange(candidatePlan.Warnings);
                combined.IntegrityError ??= candidatePlan.IntegrityError;
            }

            combined.Warnings.Add("Totals are per mod; later mods may add backups for earlier mods' files.");
            try
            {
                var enabledMods = _viewModel.Mods.Where(mod => mod.Enabled).ToList();
                DependencyPlan dependencies = DependencyResolver.Resolve(enabledMods, _viewModel.Mods);
                foreach (string missing in dependencies.Missing.Take(8))
                {
                    combined.Warnings.Add($"Missing requirement: {missing} is not in the library.");
                }

                foreach (string disabled in dependencies.Disabled.Take(8))
                {
                    combined.Warnings.Add($"Disabled requirement: {disabled} is installed but disabled.");
                }

                foreach (string cycle in dependencies.Cycles.Take(4))
                {
                    combined.Warnings.Add($"Dependency cycle around: {cycle}");
                }
            }
            catch (Exception exception)
            {
                AppLog.Warn("Dependency pre-check skipped: " + exception.Message);
            }

            if (!await Dialogs.DeployPlan(this, "Deploy enabled packages", combined))
            {
                return;
            }
        }

        // The bulk path already reports per-package progress; surface it instead of leaving the
        // header bar indeterminate for the whole deployment.
        var progress = new Progress<OperationProgress>(report =>
        {
            if (report.Total > 0)
            {
                _busyBar.IsIndeterminate = false;
                _busyBar.Value = report.Fraction * 100;
                _busyText.Text = $"{report.Message} · {report.Current}/{report.Total}"
                    + (report.EstimatedRemaining is { } eta ? $" · {Eta(eta)}" : "");
            }
            else
            {
                _busyText.Text = report.Message;
            }
        });

        BeginBusy("Deploying enabled packages…");
        try
        {
            LoadSummary summary = await _viewModel.DeployAllAsync(targetDir, progress);
            RefreshAll();
            var lines = new List<string> { $"{summary.Loaded.Count} mod(s) loaded in order." };
            if (summary.Skipped.Count > 0)
            {
                lines.Add("\nSkipped:\n" + string.Join("\n", summary.Skipped.Take(6).Select(item => $"• {item.Name}: {item.Why}")));
            }

            if (summary.Failed.Count > 0)
            {
                lines.Add("\nFailed:\n" + string.Join("\n", summary.Failed.Take(6).Select(item => $"• {item.Name}: {item.Why}")));
            }

            if (summary.BudgetWarnings.Count > 0)
            {
                lines.Add("\nPerformance notes:\n"
                    + string.Join("\n", summary.BudgetWarnings.Take(6).Select(note => "• " + note)));
            }

            await Dialogs.Info(this, summary.Failed.Count > 0 ? "Finished with problems" : "Load complete",
                string.Join("\n", lines));
            if (summary.Failed.Count == 0)
            {
                NotifyUndoAvailable($"{summary.Loaded.Count} mod(s) deployed.");
            }
        }
        catch (Exception exception)
        {
            await Dialogs.Info(this, "Could not load mods", exception.Message);
        }
        finally
        {
            EndBusy();
        }
    }

    private static string Eta(TimeSpan remaining) =>
        remaining.TotalSeconds < 1 ? "<1s"
        : remaining.TotalSeconds < 60 ? $"{remaining.TotalSeconds:0}s"
        : $"{remaining.TotalMinutes:0.#}m";

    private async Task UnloadAllAsync()
    {
        string? targetDir = await TargetDirOrWarnAsync();
        if (targetDir is null)
        {
            return;
        }

        var loaded = _viewModel.LoadOrder.Where(mod => mod.Installed).ToList();
        if (loaded.Count == 0)
        {
            await Dialogs.Info(this, "Nothing to unload", "No mods are currently loaded.");
            return;
        }

        bool confirmed = await Dialogs.Confirm(this, "Unload all",
            $"Unload {loaded.Count} mod(s) and restore every backed-up file?\n\nMods are unloaded in reverse load order.",
            "Unload all", true);
        if (!confirmed)
        {
            return;
        }

        int restored = 0;
        var errors = new List<string>();
        BeginBusy($"Unloading {loaded.Count} mod(s)…");
        _busyBar.IsIndeterminate = false;
        _busyBar.Value = 0;
        try
        {
            int done = 0;
            foreach (var mod in loaded.AsEnumerable().Reverse())
            {
                _busyText.Text = $"Unloading {done + 1}/{loaded.Count}: {mod.Name}…";
                _busyBar.Value = done * 100.0 / loaded.Count;
                done++;
                try
                {
                    restored += await _viewModel.UnloadAsync(mod, targetDir);
                }
                catch (Exception exception)
                {
                    errors.Add($"{mod.Name}: {exception.Message}");
                }
            }
        }
        finally
        {
            EndBusy();
        }

        RefreshAll();
        string message = $"Unloaded {loaded.Count - errors.Count} mod(s). {restored} original file(s) restored.";
        if (errors.Count > 0)
        {
            message += "\n\nFailed:\n" + string.Join("\n", errors.Take(8));
        }

        await Dialogs.Info(this, errors.Count == 0 ? "Unload complete" : "Unload finished with problems", message);
        if (errors.Count == 0)
        {
            NotifyUndoAvailable($"{loaded.Count} mod(s) unloaded.");
        }
    }

    private void ToggleSelected(ModRecord mod)
    {
        _viewModel.Toggle(mod, !mod.Enabled);
        RefreshAll();
    }

    private async Task VerifySelectedAsync(ModRecord mod)
    {
        BeginBusy($"Verifying {mod.Name}…");
        try
        {
            PackageVerification result = await _viewModel.VerifyAsync(mod);
            await Dialogs.Info(this, result.Matches ? "Mod verification" : "Verification failed", result.Message);
        }
        finally
        {
            EndBusy();
        }
    }

    private async Task CheckModUpdateAsync(ModRecord mod)
    {
        BeginBusy($"Checking {mod.Name}…");
        try
        {
            LinkUpdate update = await _viewModel.CheckModUpdateAsync(mod);
            await Dialogs.Info(this, "Update check",
                $"{update.Status}: {update.Detail}\n\n{update.Url}");
        }
        catch (Exception exception)
        {
            await Dialogs.Info(this, "Update check failed", exception.Message);
        }
        finally
        {
            EndBusy();
        }
    }

    private async Task UpdateModAsync(ModRecord mod)
    {
        string? targetDir = null;
        if (mod.Installed)
        {
            targetDir = await TargetDirOrWarnAsync();
            if (targetDir is null)
            {
                return;
            }
        }

        bool confirmed = await Dialogs.Confirm(
            this,
            "Update from source",
            $"Check the saved source link for {mod.Name} and replace the package if it changed?\n\n"
            + "The old package is kept for one-step undo. Nothing is uploaded.",
            confirmText: "Check and update");
        if (!confirmed)
        {
            return;
        }

        BeginBusy($"Updating {mod.Name}…");
        try
        {
            ModUpdateResult result = await _viewModel.UpdateModAsync(mod, targetDir);
            RefreshAll();
            await Dialogs.Info(this, "Update", result.Message);
        }
        catch (Exception exception) when (
            exception is PackageException or IOException or UnauthorizedAccessException
                or InvalidOperationException or System.Net.Http.HttpRequestException)
        {
            await Dialogs.Info(this, "Update failed", exception.Message);
        }
        finally
        {
            EndBusy();
        }
    }

    private async Task ResolveDependenciesAsync(ModRecord mod)
    {
        DependencyPlan plan = _viewModel.DependencyPlanFor(mod);
        var lines = new List<string>();
        if (plan.Ordered.Count > 0)
        {
            lines.Add("Deploy order: " + string.Join(" -> ", plan.Ordered.Select(item => item.Name)));
        }

        if (plan.ToDeploy.Count > 0)
        {
            lines.Add("Not deployed: " + string.Join(", ", plan.ToDeploy.Select(item => item.Name)));
        }

        if (plan.Missing.Count > 0)
        {
            lines.Add("Missing from the library: " + string.Join(", ", plan.Missing));
        }

        if (plan.Disabled.Count > 0)
        {
            lines.Add("Disabled dependencies: " + string.Join(", ", plan.Disabled));
        }

        if (plan.Cycles.Count > 0)
        {
            lines.Add("Dependency cycle: " + string.Join(", ", plan.Cycles));
        }

        await Dialogs.Info(this, "Dependencies",
            lines.Count == 0 ? "No declared dependencies." : string.Join("\n", lines));
    }

    private async Task RenameAsync(ModRecord mod)
    {
        string? name = await Dialogs.Prompt(this, "Rename mod", "Mod name:", mod.Name);
        if (name is null || name.Trim().Length == 0)
        {
            return;
        }

        _viewModel.Rename(mod, name);
        RefreshAll();
    }

    private async Task UnloadAsync(ModRecord mod)
    {
        string? targetDir = await TargetDirOrWarnAsync();
        if (targetDir is null)
        {
            return;
        }

        if (Settings.ConfirmUnload)
        {
            bool confirmed = await Dialogs.Confirm(this, "Unload mod",
                "Unload this mod and restore the files it backed up?", "Unload");
            if (!confirmed)
            {
                return;
            }
        }

        BeginBusy($"Unloading {mod.Name}…");
        try
        {
            int restored = await _viewModel.UnloadAsync(mod, targetDir);
            RefreshAll();
            await Dialogs.Info(this, "Mod unloaded", $"Unload complete. {restored} original file(s) restored.");
        }
        catch (Exception exception)
        {
            await Dialogs.Info(this, "Unload failed", exception.Message);
        }
        finally
        {
            EndBusy();
        }
    }

    private async Task RemoveAsync(ModRecord mod)
    {
        if (Settings.ConfirmDelete)
        {
            bool confirmed = await Dialogs.Confirm(this, "Remove mod",
                "Remove this mod from the library?\n\nUnload it first if it is currently deployed.", "Remove", true);
            if (!confirmed)
            {
                return;
            }
        }

        try
        {
            _viewModel.Remove(mod);
            _selectedModId = null;
            RefreshAll();
        }
        catch (Exception exception)
        {
            await Dialogs.Info(this, "Cannot remove", exception.Message);
        }
    }

    private async Task<bool> SaveVariablesAsync(ModRecord mod)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        var declared = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (field, read) in _fieldReaders)
        {
            declared.Add(field.Key);
            values[field.Key] = read();
        }

        var problems = new List<string>();
        var customKeys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (_, keyBox, valueBox) in _customRows)
        {
            string key = keyBox.Text?.Trim() ?? "";
            string value = valueBox.Text ?? "";
            if (key.Length == 0)
            {
                if (value.Length > 0)
                {
                    problems.Add("A custom entry has a value but no key. Give it a key or remove the row.");
                }

                continue;
            }

            if (declared.Contains(key))
            {
                problems.Add($"“{key}” is already a declared field above.");
                continue;
            }

            if (!customKeys.Add(key))
            {
                problems.Add($"“{key}” appears more than once in the custom entries.");
                continue;
            }

            values[key] = value;
        }

        if (problems.Count > 0)
        {
            await Dialogs.Info(this, "Check the custom entries",
                string.Join("\n", problems.Distinct(StringComparer.Ordinal).Take(8)));
            return false;
        }

        try
        {
            _viewModel.SaveValues(mod, values);
        }
        catch (Exception exception)
        {
            await Dialogs.Info(this, "Could not save variables", exception.Message);
            return false;
        }

        _configDirty = false;
        if (_configDirtyBadge is not null)
        {
            _configDirtyBadge.IsVisible = false;
        }

        RefreshAll();
        await Dialogs.Info(this, "Variables saved", "Values are stored with this mod.");
        return true;
    }

    private async Task SaveAndRedeployAsync(ModRecord mod)
    {
        if (!await SaveVariablesAsync(mod))
        {
            return;
        }

        await DeploySelectedAsync();
    }

    private async Task ResetVariablesAsync(ModRecord mod)
    {
        bool confirmed = await Dialogs.Confirm(this, "Reset variables",
            "Reset every variable of this mod to its default value?", "Reset");
        if (!confirmed)
        {
            return;
        }

        _viewModel.ResetValues(mod);
        _configDirty = false;
        RefreshAll();
    }

    private void MoveMod(string modId, int delta)
    {
        var mod = _viewModel.Get(modId);
        if (mod is null)
        {
            return;
        }

        if (_viewModel.Move(mod, delta))
        {
            RefreshOrder();
            RefreshLibrary();
        }
    }

    private void MoveModTo(string modId, int target)
    {
        var mod = _viewModel.Get(modId);
        if (mod is null)
        {
            return;
        }

        if (_viewModel.MoveTo(mod, target))
        {
            RefreshOrder();
            RefreshLibrary();
        }
    }

    private async Task ChooseTargetAsync()
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Select a target folder",
            AllowMultiple = false,
        });

        string? path = folders.FirstOrDefault()?.TryGetLocalPath();
        if (path is null)
        {
            return;
        }

        _services.Settings.Current.TargetPath = path;
        _services.Settings.Save();
        RefreshTarget();
    }

    private void SaveTarget()
    {
        string path = _targetPath.Text?.Trim() ?? "";
        _services.Settings.Current.TargetPath = path;
        if (path.Length > 0)
        {
            _services.Settings.Current.RememberTarget(path);
        }

        _services.Settings.Save();
        RefreshTarget();
    }

    private async Task SaveProfileAsync()
    {
        string name = _profileName.Text?.Trim() ?? "";
        try
        {
            var profile = _viewModel.SaveProfile(name);
            _profileName.Text = "";
            RefreshAll();
            await Dialogs.Info(this, "Profile saved",
                $"“{profile.Name}” now holds {profile.Enabled.Count} mod(s) and their variables.");
        }
        catch (Exception exception)
        {
            await Dialogs.Info(this, "Could not save profile", exception.Message);
        }
    }

    private async Task ApplyProfileAsync(ModProfile profile)
    {
        bool confirmed = await Dialogs.Confirm(this, "Apply profile",
            $"Apply “{profile.Name}”?\n\nEnabled flags and saved variables will be replaced.", "Apply");
        if (!confirmed)
        {
            return;
        }

        try
        {
            string? targetDir = await TargetDirOrWarnAsync(warn: false);
            BeginBusy($"Applying profile “{profile.Name}”…");
            int applied = await Task.Run(() => _viewModel.ApplyProfile(profile, targetDir));
            Settings.AppliedProfile = profile.Name;
            _services.Settings.Save();
            RefreshAll();
            await Dialogs.Info(this, "Profile applied",
                $"{applied} mod configuration(s) restored from “{profile.Name}”." +
                (targetDir is null ? "\n\nNo target folder set, so config files were not rewritten." : ""));
        }
        catch (Exception exception)
        {
            await Dialogs.Info(this, "Could not apply profile", exception.Message);
        }
        finally
        {
            EndBusy();
        }
    }

    private async Task SwitchProfileAsync(ModProfile profile)
    {
        string? targetDir = await TargetDirOrWarnAsync();
        if (targetDir is null)
        {
            return;
        }

        var currentMods = _viewModel.Mods;
        var byId = currentMods.ToDictionary(mod => mod.Id, StringComparer.Ordinal);
        int willEnable = 0;
        int willDisable = 0;
        int willUnload = 0;
        int willDeploy = 0;
        foreach (var (id, wanted) in profile.Enabled)
        {
            if (!byId.TryGetValue(id, out ModRecord? current))
            {
                continue;
            }

            if (wanted && !current.Enabled)
            {
                willEnable++;
                if (current.Installed)
                {
                    willDeploy++;
                }
            }
            else if (!wanted && current.Enabled)
            {
                willDisable++;
                if (current.Installed)
                {
                    willUnload++;
                }
            }
        }

        var diff = new List<string>
        {
            $"Apply “{profile.Name}” and make the target match it?",
            "",
            $"• {willEnable} mod(s) will be enabled",
            $"• {willDisable} mod(s) will be disabled",
            $"• {willUnload} deployed mod(s) will be unloaded",
            $"• {willDeploy} enabled mod(s) will be deployed",
            "",
            "Mods that already match are left untouched.",
        };
        bool confirmed = await Dialogs.Confirm(
            this,
            "Switch profile",
            string.Join("\n", diff),
            "Switch");
        if (!confirmed)
        {
            return;
        }

        if (Settings.BackupSavesBeforeProfileSwitch)
        {
            string saveFolder = Settings.SaveFolder.Trim();
            if (saveFolder.Length > 0 && Directory.Exists(saveFolder))
            {
                string profileId = string.IsNullOrWhiteSpace(profile.Id) ? profile.Name : profile.Id;
                try
                {
                    await Task.Run(() => _services.Manager.SaveGames.Backup(
                        profileId, saveFolder, $"before switch to {profile.Name}"));
                }
                catch (Exception exception) when (
                    exception is IOException or UnauthorizedAccessException or InvalidOperationException
                        or DirectoryNotFoundException)
                {
                    bool proceed = await Dialogs.Confirm(this, "Save backup failed",
                        "The saves could not be backed up: " + exception.Message
                        + "\n\nSwitch the profile anyway?",
                        "Switch anyway", true);
                    if (!proceed)
                    {
                        return;
                    }
                }
            }
        }

        BeginBusy($"Switching to {profile.Name}\u2026");
        try
        {
            ProfileSwitchResult result = await Task.Run(() => _viewModel.SwitchProfile(profile, targetDir));
            if (result.Failed.Count == 0)
            {
                Settings.AppliedProfile = profile.Name;
                _services.Settings.Save();
            }

            RefreshAll();

            var lines = new List<string>
            {
                $"{result.Deployed.Count} deployed | {result.Unloaded.Count} unloaded | "
                + $"{result.Unchanged.Count} unchanged | {result.ConfigsApplied} value set(s) restored.",
            };
            if (result.Skipped.Count > 0)
            {
                lines.Add("\nSkipped:\n" + string.Join("\n",
                    result.Skipped.Take(6).Select(item => $"- {item.Name}: {item.Why}")));
            }

            if (result.Failed.Count > 0)
            {
                lines.Add("\nFailed:\n" + string.Join("\n",
                    result.Failed.Take(6).Select(item => $"- {item.Name}: {item.Why}")));
            }

            await Dialogs.Info(this,
                result.Failed.Count > 0 ? "Switched with problems" : "Profile switched",
                string.Join("\n", lines));
            if (result.Failed.Count == 0)
            {
                NotifyUndoAvailable($"Switched to “{profile.Name}”.");
            }
        }
        catch (Exception exception)
        {
            await Dialogs.Info(this, "Could not switch profile", exception.Message);
        }
        finally
        {
            EndBusy();
        }
    }

    private async Task RenameProfileAsync(ModProfile profile)
    {
        string? name = await Dialogs.Prompt(this, "Rename profile", "Profile name:", profile.Name);
        if (name is null || name.Trim().Length == 0)
        {
            return;
        }

        _viewModel.RenameProfile(profile, name);
        if (string.Equals(Settings.AppliedProfile, profile.Name, StringComparison.OrdinalIgnoreCase))
        {
            Settings.AppliedProfile = name.Trim();
            _services.Settings.Save();
        }

        RefreshProfiles();
    }

    private async Task DeleteProfileAsync(ModProfile profile)
    {
        bool confirmed = await Dialogs.Confirm(this, "Delete profile",
            $"Delete “{profile.Name}”? This does not change your mods.", "Delete", true);
        if (!confirmed)
        {
            return;
        }

        _viewModel.DeleteProfile(profile);
        if (string.Equals(Settings.AppliedProfile, profile.Name, StringComparison.OrdinalIgnoreCase))
        {
            Settings.AppliedProfile = "";
            _services.Settings.Save();
        }

        RefreshProfiles();
    }

    private async Task ClearHistoryAsync()
    {
        if (_services.History.Current.Entries.Count == 0)
        {
            return;
        }

        bool confirmed = await Dialogs.Confirm(this, "Clear activity log",
            "Remove all entries from the local activity history?", "Clear log", true);
        if (!confirmed)
        {
            return;
        }

        _viewModel.ClearHistory();
        RefreshAll();
    }

    private static void OpenFolderInExplorer(string path)
    {
        if (!Directory.Exists(path))
        {
            return;
        }

        Process.Start(new ProcessStartInfo
        {
            FileName = path,
            UseShellExecute = true,
        });
    }

    /// <summary>Opens an http(s) address in the user's browser. No network from the app itself.</summary>
    private static void OpenUrlInBrowser(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? uri)
            || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp))
        {
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = uri.AbsoluteUri,
                UseShellExecute = true,
            });
        }
        catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            // No browser handler: nothing changes on disk.
        }
    }

    /// <summary>Opens Explorer with the file or folder selected, falling back to its parent folder.</summary>
    private static void RevealInExplorer(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        try
        {
            if (File.Exists(path))
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = "explorer.exe",
                    Arguments = $"/select,\"{path}\"",
                    UseShellExecute = true,
                });
                return;
            }
        }
        catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            // Fall through to opening the parent folder.
        }

        OpenFolderInExplorer(Directory.Exists(path) ? path : Path.GetDirectoryName(path) ?? "");
    }
}
