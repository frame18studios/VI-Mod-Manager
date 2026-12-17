using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using ViModManager.Core;
using ViModManager.Models;

namespace ViModManager.Views;

public partial class MainWindow
{
    private sealed record HealthIssue(string Text, string ActionLabel, Action Action, bool IsWarning);

    private StackPanel _healthList = null!;
    private TextBlock _healthDriftStat = null!;
    private TextBlock _healthMissingStat = null!;
    private TextBlock _healthOverlapStat = null!;
    private TextBlock _healthTrashStat = null!;
    private TextBlock _healthScanNote = null!;
    private Dictionary<string, BaselineDrift> _driftCache = new(StringComparer.Ordinal);
    private int _healthRequirementWarnings;
    private bool _healthScanning;
    private bool _healthDirty = true;

    private Control BuildHealthPage()
    {
        var root = Ui.VStack(14);

        var metrics = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*,*,*") };
        AddStatTile(metrics, 0, Icons.Shield, "Drifted", _healthDriftStat = Ui.Stat("0", true));
        AddStatTile(metrics, 1, Icons.Warning, "Missing", _healthMissingStat = Ui.Stat("0"));
        AddStatTile(metrics, 2, Icons.Order, "Overlaps", _healthOverlapStat = Ui.Stat("0"));
        AddStatTile(metrics, 3, Icons.Trash, "In bin", _healthTrashStat = Ui.Stat("0"));
        root.Children.Add(Ui.Panel(metrics, "panel"));

        var (checksCard, checksBody) = SectionCard("Checks");
        _healthScanNote = Ui.Muted("Scanning…", true, 11);
        checksBody.Children.Add(_healthScanNote);

        var actions = new WrapPanel();
        actions.Children.Add(Spaced(Ui.BusyBtn("Re-scan", RescanHealthAsync, "chip",
            "Check deployed files, packages and path overlaps")));
        actions.Children.Add(Spaced(Ui.BusyBtn("Repair drifted", RepairDriftedAsync, "primary chip",
            "Re-extract deployed files that changed outside the app")));
        actions.Children.Add(Spaced(Ui.BusyBtn("Audit deployed", AuditDeployedAsync, "chip",
            "Compare every deployed file with its package bytes")));
        actions.Children.Add(Spaced(Ui.BusyBtn("Verify packages", VerifyAllPackagesAsync, "chip",
            "Hash every package and compare with its record")));
        actions.Children.Add(Spaced(Ui.Btn("Diagnostics", () => _ = CreateDiagnosticsBundleAsync(), "chip",
            "Local ZIP of logs; nothing is uploaded")));
        checksBody.Children.Add(actions);

        _healthList = Ui.VStack(8);
        checksBody.Children.Add(_healthList);
        root.Children.Add(checksCard);

        var (recoveryCard, recoveryBody) = SectionCard("Recovery");
        var recoveryRow = new WrapPanel();
        recoveryRow.Children.Add(Spaced(Ui.Btn("Recycle bin →", () => GoTab(Pages.Activity, Tabs.ActivityTrash), "link")));
        recoveryRow.Children.Add(Spaced(Ui.Btn("Activity log →", () => GoTab(Pages.Activity, Tabs.ActivityHistory), "link")));
        recoveryBody.Children.Add(recoveryRow);
        root.Children.Add(recoveryCard);

        var (receiptCard, receiptBody) = SectionCard("Support");
        receiptBody.Children.Add(Ui.Muted(
            "A Markdown list of deployed packages, hashes and paths. Local only.", true, 11));
        receiptBody.Children.Add(Ui.BusyBtn("Export receipt", ExportReceiptAsync, "chip",
            "Write a .md receipt for a support post"));
        root.Children.Add(receiptCard);

        return PageScroller(root);
    }

    private void RefreshHealth()
    {
        if (_healthList is null)
        {
            return;
        }

        // A hidden page keeps its old numbers until it is opened again, so an operation on another
        // page never starts a full hash pass in the background.
        if (_healthDirty && !_healthScanning && IsActiveTab(Pages.Home, Tabs.HomeHealth))
        {
            _ = RescanHealthAsync();
        }

        RenderHealth();
    }

    private async Task RescanHealthAsync()
    {
        if (_healthScanning || _healthList is null)
        {
            return;
        }

        _healthScanning = true;
        _healthScanNote.Text = "Scanning…";
        string target = Settings.TargetPath.Trim();
        var installed = _viewModel.Mods.Where(mod => mod.Installed).Select(mod => mod.Id).ToList();

        try
        {
            if (target.Length > 0 && Directory.Exists(target) && installed.Count > 0)
            {
                _driftCache = await Task.Run(() =>
                {
                    var map = new Dictionary<string, BaselineDrift>(StringComparer.Ordinal);
                    foreach (string id in installed)
                    {
                        ModRecord? record = _viewModel.Get(id);
                        if (record is null)
                        {
                            continue;
                        }

                        BaselineDrift drift = _viewModel.BaselineDrift(record, target);
                        if (drift.IsDrifted)
                        {
                            map[id] = drift;
                        }
                    }

                    return map;
                });
            }
            else
            {
                _driftCache = new Dictionary<string, BaselineDrift>(StringComparer.Ordinal);
            }

            _healthRequirementWarnings = await Task.Run(() =>
            {
                int count = 0;
                foreach (var mod in _viewModel.Mods.Where(candidate => candidate.Enabled))
                {
                    try
                    {
                        count += _viewModel.RequirementWarnings(mod).Count;
                    }
                    catch (Exception exception)
                    {
                        // One unreadable manifest must not hide every other doctor result.
                        AppLog.Warn($"Requirement scan skipped for '{mod.Name}': {exception.Message}");
                    }
                }

                return count;
            });

            _healthDirty = false;
            _healthScanNote.Text = "Scanned at " + DateTime.Now.ToString("HH:mm:ss", CultureInfo.InvariantCulture) + ".";
        }
        catch (Exception exception)
        {
            _healthScanNote.Text = "Scan failed: " + exception.Message;
        }
        finally
        {
            _healthScanning = false;
            RenderHealth();
        }
    }

    private void RenderHealth()
    {
        var mods = _viewModel.Mods;
        int driftedMods = 0;
        int driftedFiles = 0;
        foreach (var mod in mods)
        {
            if (_driftCache.TryGetValue(mod.Id, out BaselineDrift? drift))
            {
                driftedMods++;
                driftedFiles += drift.Files.Count;
            }
        }

        int missingArchives = mods.Count(mod => !File.Exists(Path.Combine(_services.ModsDir, mod.Package)));
        int overlaps = _viewModel.Conflicts().Count;
        var trash = _viewModel.Trash();

        _healthDriftStat.Text = driftedFiles.ToString(CultureInfo.InvariantCulture);
        _healthMissingStat.Text = missingArchives.ToString(CultureInfo.InvariantCulture);
        _healthOverlapStat.Text = overlaps.ToString(CultureInfo.InvariantCulture);
        _healthTrashStat.Text = trash.Count.ToString(CultureInfo.InvariantCulture);

        Ui.Clear(_healthList);
        var issues = new List<HealthIssue>();

        if (_viewModel.HasCorruptJournal)
        {
            issues.Add(new HealthIssue(
                "Transaction record is unreadable: " + _viewModel.RecoveryWarning,
                "Acknowledge",
                () =>
                {
                    _viewModel.AcknowledgeCorruptJournal();
                    _healthDirty = true;
                    RefreshAll();
                },
                true));
        }
        else if (_viewModel.RecoveryWarning is { } recovery)
        {
            issues.Add(new HealthIssue("Interrupted operation: " + recovery, "History →", () => GoTab(Pages.Activity, Tabs.ActivityHistory), true));
        }

        string target = Settings.TargetPath.Trim();
        if (target.Length == 0)
        {
            issues.Add(new HealthIssue("No target folder is set.", "Set folder →", () => Go(Pages.Target), true));
        }
        else if (!Directory.Exists(target))
        {
            issues.Add(new HealthIssue("The target folder is missing.", "Fix →", () => Go(Pages.Target), true));
        }

        if (driftedFiles > 0)
        {
            issues.Add(new HealthIssue(
                $"{driftedFiles} file(s) in {driftedMods} package(s) changed outside the app.",
                "Repair",
                () => _ = RepairDriftedAsync(),
                true));
        }

        if (missingArchives > 0)
        {
            issues.Add(new HealthIssue($"{missingArchives} package archive(s) are missing.", "Library →", () => Go(Pages.Library), true));
        }

        int deployedDisabled = mods.Count(mod => mod.Installed && !mod.Enabled);
        if (deployedDisabled > 0)
        {
            issues.Add(new HealthIssue(
                $"{deployedDisabled} deployed package(s) are disabled.",
                "Library →",
                () => Go(Pages.Library),
                false));
        }

        int enabledPending = mods.Count(mod => mod.Enabled && !mod.Installed);
        if (target.Length > 0 && Directory.Exists(target) && enabledPending > 0)
        {
            issues.Add(new HealthIssue(
                $"{enabledPending} enabled package(s) are not deployed.",
                "Deploy",
                () => _ = LoadAllAsync(),
                false));
        }

        if (_healthRequirementWarnings > 0)
        {
            issues.Add(new HealthIssue(
                $"{_healthRequirementWarnings} dependency warning(s) across enabled packages.",
                "Library →",
                () => Go(Pages.Library),
                false));
        }

        if (target.Length > 0 && Directory.Exists(target))
        {
            try
            {
                string? volume = Path.GetPathRoot(Path.GetFullPath(target));
                if (volume is not null)
                {
                    var drive = new DriveInfo(volume);
                    const long lowSpace = 2L * 1024 * 1024 * 1024;
                    if (drive.IsReady && drive.AvailableFreeSpace < lowSpace)
                    {
                        issues.Add(new HealthIssue(
                            "Low disk space on the target volume: "
                            + PackageFetcher.FormatBytes(drive.AvailableFreeSpace) + " free.",
                            "Target →",
                            () => Go(Pages.Target),
                            true));
                    }
                }
            }
            catch (Exception exception) when (exception is ArgumentException or IOException or UnauthorizedAccessException)
            {
                AppLog.Warn("Free-space check skipped: " + exception.Message);
            }
        }

        if (overlaps > 0)
        {
            issues.Add(new HealthIssue($"{overlaps} path overlap(s) in the load order.", "Load order →", () => Go(Pages.LoadOrder), false));
        }

        int duplicates = mods
            .Where(mod => mod.Sha256.Length > 0)
            .GroupBy(mod => mod.Sha256, StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() > 1)
            .Sum(group => group.Count() - 1);
        if (duplicates > 0)
        {
            issues.Add(new HealthIssue($"{duplicates} duplicate package(s) in the library.", "Library →", () => Go(Pages.Library), false));
        }

        if (trash.Count > 0)
        {
            long bytes = trash.Sum(entry => entry.Bytes);
            issues.Add(new HealthIssue(
                $"{trash.Count} item(s) in the recycle bin ({PackageFetcher.FormatBytes(bytes)}).",
                "Open bin →",
                () => GoTab(Pages.Activity, Tabs.ActivityTrash),
                false));
        }

        if (issues.Count == 0)
        {
            var okRow = Ui.HStack(9);
            okRow.Children.Add(Icons.Tinted(Icons.Check, 15, "GoodBrush"));
            okRow.Children.Add(Ui.Text("No problems found.", null, true, 12.5));
            _healthList.Children.Add(Ui.Inset(okRow, new Thickness(13)));
            return;
        }

        foreach (HealthIssue issue in issues)
        {
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };
            var icon = Icons.Tinted(issue.IsWarning ? Icons.Warning : Icons.Import, 14,
                issue.IsWarning ? "WarnBrush" : "AccentBrush");
            icon.Margin = new Thickness(0, 2, 10, 0);
            row.Children.Add(icon);

            var message = Ui.Muted(issue.Text, true, 12.5);
            message.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(message, 1);
            row.Children.Add(message);

            var action = Ui.Btn(issue.ActionLabel, issue.Action, "link");
            action.Margin = new Thickness(10, 0, 0, 0);
            action.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(action, 2);
            row.Children.Add(action);

            _healthList.Children.Add(Ui.Inset(row, new Thickness(13, 10)));
        }
    }

    private async Task RepairDriftedAsync()
    {
        string target = Settings.TargetPath.Trim();
        if (target.Length == 0 || !Directory.Exists(target))
        {
            await Dialogs.Info(this, "No target folder",
                "Set an existing target folder before repairing deployed files.");
            Go(Pages.Target);
            return;
        }

        if (_healthDirty)
        {
            await RescanHealthAsync();
        }

        var drifted = _viewModel.Mods
            .Where(mod => mod.Installed && _driftCache.ContainsKey(mod.Id))
            .ToList();
        if (drifted.Count == 0)
        {
            await Dialogs.Info(this, "Nothing to repair",
                "No deployed file has changed outside the app.");
            return;
        }

        int files = drifted.Sum(mod => _driftCache[mod.Id].Files.Count);
        if (!await Dialogs.Confirm(
                this,
                "Repair drifted files",
                $"{files} file(s) in {drifted.Count} package(s) will be re-extracted from their packages. "
                + "Original pre-deployment backups stay untouched.",
                "Repair"))
        {
            return;
        }

        var errors = new List<string>();
        int repaired = 0;
        BeginBusy("Repairing drifted files…");
        try
        {
            foreach (var mod in drifted)
            {
                try
                {
                    repaired += await _viewModel.RepairAsync(mod, target);
                }
                catch (Exception exception)
                {
                    errors.Add(mod.Name + ": " + exception.Message);
                }
            }
        }
        finally
        {
            EndBusy();
        }

        _healthDirty = true;
        RefreshAll();

        string message = $"{repaired} file(s) restored from their packages.";
        if (errors.Count > 0)
        {
            message += $"\n\n{errors.Count} package(s) failed:\n" + string.Join("\n", errors.Take(8));
        }

        await Dialogs.Info(this, errors.Count == 0 ? "Repair complete" : "Repair finished with problems", message);
    }

    private async Task AuditDeployedAsync()
    {
        string target = Settings.TargetPath.Trim();
        if (target.Length == 0 || !Directory.Exists(target))
        {
            await Dialogs.Info(this, "No target folder",
                "Set an existing target folder before auditing deployed files.");
            Go(Pages.Target);
            return;
        }

        var installed = _viewModel.Mods.Where(mod => mod.Installed).ToList();
        if (installed.Count == 0)
        {
            await Dialogs.Info(this, "Nothing deployed", "No package is currently deployed.");
            return;
        }

        int verified = 0;
        int missing = 0;
        int modified = 0;
        int unreadable = 0;
        BeginBusy("Auditing deployed files…");
        try
        {
            foreach (var mod in installed)
            {
                DeploymentAudit audit = await _viewModel.AuditAsync(mod, target);
                verified += audit.Verified;
                missing += audit.Missing;
                modified += audit.Modified;
                unreadable += audit.Unreadable;
            }
        }
        catch (Exception exception)
        {
            await Dialogs.Info(this, "Audit failed", exception.Message);
            return;
        }
        finally
        {
            EndBusy();
        }

        var lines = new List<string> { $"{verified} file(s) match their packages." };
        if (missing > 0)
        {
            lines.Add($"{missing} file(s) are missing.");
        }

        if (modified > 0)
        {
            lines.Add($"{modified} file(s) changed outside the app.");
        }

        if (unreadable > 0)
        {
            lines.Add($"{unreadable} file(s) could not be read.");
        }

        await Dialogs.Info(this, missing + modified + unreadable == 0 ? "Deployment is clean" : "Deployment problems",
            string.Join("\n", lines));
    }

    private async Task ExportReceiptAsync()
    {
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Export a deployment receipt",
            SuggestedFileName = "vimm-receipt.md",
            DefaultExtension = "md",
            FileTypeChoices = new[]
            {
                new FilePickerFileType("Markdown") { Patterns = new[] { "*.md" } },
            },
        });

        string? path = file?.TryGetLocalPath();
        if (path is null)
        {
            return;
        }

        try
        {
            string text = DeploymentReceipt.BuildMarkdown(
                _services.Manager,
                Settings.TargetPath,
                AppInfo.DisplayVersion,
                AppInfo.Channel);
            await File.WriteAllTextAsync(path, text);
            await Dialogs.Info(this, "Receipt exported", path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            await Dialogs.Info(this, "Could not export receipt", exception.Message);
        }
    }

    private async Task VerifyAllPackagesAsync()
    {
        var mods = _viewModel.Mods.ToList();
        if (mods.Count == 0)
        {
            return;
        }

        var failures = new List<string>();
        BeginBusy("Verifying packages…");
        try
        {
            foreach (var mod in mods)
            {
                PackageVerification result = await _viewModel.VerifyAsync(mod);
                if (!result.Matches)
                {
                    failures.Add(mod.Name + " — " + result.Message);
                }
            }
        }
        finally
        {
            EndBusy();
        }

        string message = failures.Count == 0
            ? $"{mods.Count} package(s) match their SHA-256 records."
            : $"{failures.Count} of {mods.Count} package(s) failed verification:\n\n"
              + string.Join("\n", failures.Take(8));

        await Dialogs.Info(this, failures.Count == 0 ? "Packages verified" : "Package problems", message);
    }
}
