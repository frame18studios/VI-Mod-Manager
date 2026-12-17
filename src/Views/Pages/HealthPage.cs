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
        actions.Children.Add(Spaced(Ui.BusyBtn("Re-scan", ForceHealthScanAsync, "chip",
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
        if (IsActiveTab(Pages.Home, Tabs.HomeHealth))
        {
            KickHealthScan();
        }

        RenderHealth();
    }

    /// <summary>Starts the shared drift/requirement scan once; both Home and Health read its result.</summary>
    private void KickHealthScan()
    {
        if (_healthDirty && !_healthScanning)
        {
            _ = EnsureHealthScanAsync();
        }
    }

    private Task? _healthScanTask;

    /// <summary>
    /// Returns the running scan, reuses a fresh result, or starts a new scan when the data is
    /// dirty. Callers can await it without ever starting two hash passes at once.
    /// </summary>
    private Task EnsureHealthScanAsync()
    {
        if (_healthScanTask is { IsCompleted: false })
        {
            return _healthScanTask;
        }

        if (!_healthDirty)
        {
            return Task.CompletedTask;
        }

        _healthScanTask = RescanHealthAsync();
        return _healthScanTask;
    }

    private async Task ForceHealthScanAsync()
    {
        _healthDirty = true;
        await EnsureHealthScanAsync();
    }

    private async Task RescanHealthAsync()
    {
        if (_healthScanning)
        {
            return;
        }

        _healthScanning = true;
        if (_healthScanNote is not null)
        {
            _healthScanNote.Text = "Scanning…";
        }

        string target = Settings.TargetPath.Trim();
        var installed = _viewModel.Mods.Where(mod => mod.Installed).Select(mod => mod.Id).ToList();
        bool completed = false;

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
            completed = true;
            if (_healthScanNote is not null)
            {
                _healthScanNote.Text = "Scanned at " + DateTime.Now.ToString("HH:mm:ss", CultureInfo.InvariantCulture) + ".";
            }
        }
        catch (Exception exception)
        {
            if (_healthScanNote is not null)
            {
                _healthScanNote.Text = "Scan failed: " + exception.Message;
            }
        }
        finally
        {
            _healthScanning = false;
            RenderHealth();
            if (completed && _healthContainer is not null && IsActiveTab(Pages.Home, Tabs.HomeOverview))
            {
                Ui.RunGuarded(this, "Home refresh", RefreshOverview);
            }
        }
    }

    private void RenderHealth()
    {
        if (_healthList is null)
        {
            return;
        }

        HealthSnapshot snapshot = BuildHealthSnapshot();
        _healthDriftStat.Text = snapshot.DriftedFiles.ToString(CultureInfo.InvariantCulture);
        _healthMissingStat.Text = snapshot.MissingArchives.ToString(CultureInfo.InvariantCulture);
        _healthOverlapStat.Text = snapshot.Overlaps.ToString(CultureInfo.InvariantCulture);
        _healthTrashStat.Text = snapshot.TrashCount.ToString(CultureInfo.InvariantCulture);

        Ui.Clear(_healthList);
        if (snapshot.IsClean)
        {
            var okRow = Ui.HStack(9);
            okRow.Children.Add(Icons.Tinted(Icons.Check, 15, "GoodBrush"));
            okRow.Children.Add(Ui.Text("No problems found.", null, true, 12.5));
            _healthList.Children.Add(Ui.Inset(okRow, new Thickness(13)));
            return;
        }

        foreach (HealthIssue issue in snapshot.Issues)
        {
            _healthList.Children.Add(BuildHealthIssueRow(issue));
        }
    }

    /// <summary>
    /// The single provider for health conditions. Drift and requirement counts come from the
    /// cached scan, so this stays cheap enough to run on every Home refresh.
    /// </summary>
    private HealthSnapshot BuildHealthSnapshot()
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
        long trashBytes = trash.Sum(entry => entry.Bytes);
        int duplicates = mods
            .Where(mod => mod.Sha256.Length > 0)
            .GroupBy(mod => mod.Sha256, StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() > 1)
            .Sum(group => group.Count() - 1);
        int deployedDisabled = mods.Count(mod => mod.Installed && !mod.Enabled);
        int enabledPending = mods.Count(mod => mod.Enabled && !mod.Installed);

        string target = Settings.TargetPath.Trim();
        bool targetExists = target.Length > 0 && Directory.Exists(target);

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
                HealthSeverity.Error));
        }
        else if (_viewModel.RecoveryWarning is { } recovery)
        {
            issues.Add(new HealthIssue("Interrupted operation: " + recovery, "Open log →", OpenRecoveryLog,
                HealthSeverity.Warning));
        }

        if (mods.Count == 0)
        {
            issues.Add(new HealthIssue("No mods yet.", "Add mods →",
                () => Ui.RunGuarded(this, "Add mods", ShowAddModsAsync), HealthSeverity.Info));
        }

        if (target.Length == 0)
        {
            issues.Add(new HealthIssue("No target folder is set.", "Set folder →", () => Go(Pages.Target),
                HealthSeverity.Warning));
        }
        else if (!targetExists)
        {
            issues.Add(new HealthIssue("The target folder is missing.", "Fix →", () => Go(Pages.Target),
                HealthSeverity.Warning));
        }

        if (driftedFiles > 0)
        {
            issues.Add(new HealthIssue(
                $"{driftedFiles} file(s) in {driftedMods} mod(s) changed outside the app.",
                "Repair",
                () => Ui.RunGuarded(this, "Repair drifted files", RepairDriftedAsync),
                HealthSeverity.Warning));
        }

        if (missingArchives > 0)
        {
            issues.Add(new HealthIssue($"{missingArchives} mod archive(s) are missing.", "Library →",
                () => Go(Pages.Library), HealthSeverity.Warning));
        }

        if (deployedDisabled > 0)
        {
            issues.Add(new HealthIssue($"{deployedDisabled} deployed mod(s) are disabled.", "Library →",
                () => Go(Pages.Library), HealthSeverity.Info));
        }

        if (targetExists && enabledPending > 0)
        {
            issues.Add(new HealthIssue($"{enabledPending} enabled mod(s) are not deployed.", "Deploy",
                () => Ui.RunGuarded(this, "Deploy enabled mods", LoadAllAsync), HealthSeverity.Info));
        }

        if (_healthRequirementWarnings > 0)
        {
            issues.Add(new HealthIssue(
                $"{_healthRequirementWarnings} dependency warning(s) across enabled mods.",
                "Library →",
                () => Go(Pages.Library),
                HealthSeverity.Info));
        }

        if (targetExists)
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
                            HealthSeverity.Warning));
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
            issues.Add(new HealthIssue($"{overlaps} path overlap(s) in the load order.", "Load order →",
                () => Go(Pages.LoadOrder), HealthSeverity.Info));
        }

        if (duplicates > 0)
        {
            issues.Add(new HealthIssue($"{duplicates} duplicate mod(s) in the library.", "Library →",
                () => Go(Pages.Library), HealthSeverity.Info));
        }

        if (trash.Count > 0)
        {
            issues.Add(new HealthIssue(
                $"{trash.Count} item(s) in the recycle bin ({PackageFetcher.FormatBytes(trashBytes)}).",
                "Open bin →",
                () => GoTab(Pages.Activity, Tabs.ActivityTrash),
                HealthSeverity.Info));
        }

        return new HealthSnapshot(
            driftedMods, driftedFiles, missingArchives, overlaps, trash.Count, trashBytes,
            duplicates, deployedDisabled, enabledPending, _healthRequirementWarnings, issues);
    }

    private void OpenRecoveryLog()
    {
        string? log = AppLog.FilePath;
        if (log is not null)
        {
            OpenFolderInExplorer(Path.GetDirectoryName(log)!);
            return;
        }

        GoTab(Pages.Activity, Tabs.ActivityHistory);
    }

    internal Control BuildHealthIssueRow(HealthIssue issue)
    {
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };
        string brush = issue.Severity switch
        {
            HealthSeverity.Error => "DangerBrush",
            HealthSeverity.Warning => "WarnBrush",
            _ => "AccentBrush",
        };
        string iconPath = issue.Severity == HealthSeverity.Info ? Icons.Import : Icons.Warning;
        var icon = Icons.Tinted(iconPath, 14, brush);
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

        return Ui.Inset(row, new Thickness(13, 10));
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
        _busyBar.IsIndeterminate = false;
        _busyBar.Value = 0;
        try
        {
            for (int index = 0; index < drifted.Count; index++)
            {
                var mod = drifted[index];
                _busyText.Text = $"Repairing {index + 1}/{drifted.Count}: {mod.Name}…";
                _busyBar.Value = index * 100.0 / drifted.Count;
                try
                {
                    repaired += await _viewModel.RepairAsync(mod, target);
                }
                catch (Exception exception)
                {
                    errors.Add(mod.Name + ": " + exception.Message);
                }
            }

            _busyBar.Value = 100;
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
        _busyBar.IsIndeterminate = false;
        _busyBar.Value = 0;
        try
        {
            for (int index = 0; index < installed.Count; index++)
            {
                var mod = installed[index];
                _busyText.Text = $"Auditing {index + 1}/{installed.Count}: {mod.Name}…";
                _busyBar.Value = index * 100.0 / installed.Count;
                DeploymentAudit audit = await _viewModel.AuditAsync(mod, target);
                verified += audit.Verified;
                missing += audit.Missing;
                modified += audit.Modified;
                unreadable += audit.Unreadable;
            }

            _busyBar.Value = 100;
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
            await Dialogs.Info(this, "Verify mods",
                "The library is empty, so there is nothing to verify.");
            return;
        }

        var failures = new List<string>();
        BeginBusy("Verifying mods…");
        _busyBar.IsIndeterminate = false;
        _busyBar.Value = 0;
        try
        {
            for (int index = 0; index < mods.Count; index++)
            {
                var mod = mods[index];
                _busyText.Text = $"Verifying {index + 1}/{mods.Count}: {mod.Name}…";
                _busyBar.Value = index * 100.0 / mods.Count;
                PackageVerification result = await _viewModel.VerifyAsync(mod);
                if (!result.Matches)
                {
                    failures.Add(mod.Name + " — " + result.Message);
                }
            }

            _busyBar.Value = 100;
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
