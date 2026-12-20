using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Automation;
using Avalonia.Layout;
using Avalonia.Platform.Storage;
using ViModManager.Core;
using ViModManager.Models;

namespace ViModManager.Views;

public partial class MainWindow
{
    private TextBlock _backupsInfo = null!;
    private StackPanel _scriptPanel = null!;
    private TextBlock _scriptInfo = null!;
    private ComboBox _scriptSetCombo = null!;
    private StackPanel _opaquePanel = null!;
    private TextBlock _opaqueInfo = null!;
    private string? _guardPath;
    private TargetGuardResult _guardResult = new(false, "", Array.Empty<string>());
    private bool _refreshing;
    private int _backupScan;
    private TextBlock _treeInfo = null!;
    private StackPanel _savedTargetsPanel = null!;

    private Control BuildTargetFolderTab()
    {
        var root = Ui.VStack(14);

        var (card, body) = SectionCard("Target path");
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto,Auto,Auto") };
        _targetPath = Ui.Field("Path to the deployment folder");
        row.Children.Add(_targetPath);

        var browse = Ui.BusyBtn("Browse", ChooseTargetAsync, "ghost chip");
        browse.Margin = new Thickness(10, 0, 8, 0);
        Grid.SetColumn(browse, 1);
        row.Children.Add(browse);

        var save = Ui.Btn("Save", SaveTarget, "primary chip");
        Grid.SetColumn(save, 2);
        row.Children.Add(save);

        var refresh = Ui.Btn("Rescan", RescanTarget, "ghost chip");
        refresh.Margin = new Thickness(8, 0, 8, 0);
        Grid.SetColumn(refresh, 3);
        row.Children.Add(refresh);

        var openExplorer = Ui.Btn("Open", () => RevealInExplorer(_services.Settings.Current.TargetPath.Trim()),
            "soft chip", "Open the target folder in File Explorer");
        Grid.SetColumn(openExplorer, 4);
        row.Children.Add(openExplorer);

        body.Children.Add(row);

        _targetInfo = Ui.Muted("No folder scanned yet.", true);
        body.Children.Add(_targetInfo);

        body.Children.Add(Ui.Muted(
            "Choose a local folder you control. Deployments work with loose files; opaque containers are left unchanged.",
            false, 10.5));
        root.Children.Add(card);

        var (savedCard, savedBody) = SectionCard("Saved folders");
        savedBody.Children.Add(Ui.Muted("Switch between folders you have saved. Paths stay on this computer.", false, 10.5));
        _savedTargetsPanel = Ui.VStack(6);
        savedBody.Children.Add(_savedTargetsPanel);
        root.Children.Add(savedCard);

        var contentsBody = Ui.VStack(10);
        contentsBody.Children.Add(Ui.SectionHeader("Directory preview"));
        _targetFolders = Ui.Mono("Select a folder to see its top-level layout.", true);
        contentsBody.Children.Add(Ui.Inset(_targetFolders, new Thickness(16)));
        root.Children.Add(Ui.Panel(contentsBody, "panel"));

        return PageScroller(root);
    }

    private Control BuildTargetSnapshotsTab()
    {
        var root = Ui.VStack(14);

        var (treeCard, treeBody) = SectionCard("Pristine snapshot");
        treeBody.Children.Add(Ui.Muted(
            "Fingerprints every file in this folder (size plus SHA-256 up to 1 MB) so you can tell later whether "
            + "the game or another tool changed it. Recording is manual and replaces any earlier snapshot for this folder.",
            true, 11.5));
        _treeInfo = Ui.Muted("No snapshot for this folder.", true, 11.5);
        treeBody.Children.Add(_treeInfo);
        var treeRow = new WrapPanel();
        treeRow.Children.Add(Spaced(Ui.BusyBtn("Record snapshot", CaptureTreeBaselineAsync, "ghost chip",
            "Record the folder exactly as it is now")));
        treeRow.Children.Add(Spaced(Ui.BusyBtn("Compare", VerifyTreeBaselineAsync, "soft chip",
            "List added, removed and changed files")));
        treeRow.Children.Add(Spaced(Ui.BusyBtn("Forget", ForgetTreeBaselineAsync, "ghost chip",
            "Delete the stored snapshot, not any files")));
        treeBody.Children.Add(treeRow);
        root.Children.Add(treeCard);

        var backupsBody = Ui.VStack(10);
        var backupsHeader = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto") };
        backupsHeader.Children.Add(Ui.H2("Backups"));
        var openBackups = Ui.Btn("Open", () => OpenFolderInExplorer(_services.BackupsDir), "soft chip",
            "Open the backups folder");
        openBackups.Margin = new Thickness(8, 0, 0, 0);
        Grid.SetColumn(openBackups, 1);
        backupsHeader.Children.Add(openBackups);
        var rescanBackups = Ui.BusyBtn("Rescan", RescanBackups, "ghost chip");
        rescanBackups.Margin = new Thickness(6, 0, 0, 0);
        Grid.SetColumn(rescanBackups, 2);
        backupsHeader.Children.Add(rescanBackups);
        backupsBody.Children.Add(backupsHeader);

        _backupsInfo = Ui.Muted("Scanning…", true, 11.5);
        backupsBody.Children.Add(Ui.Inset(_backupsInfo, new Thickness(16)));

        root.Children.Add(Ui.Panel(backupsBody, "panel-soft"));
        return PageScroller(root);
    }

    private Control BuildTargetScriptsTab()
    {
        var root = Ui.VStack(14);

        var (scriptCard, scriptBody) = SectionCard("Script files (file-only)");
        scriptBody.Children.Add(Ui.Muted(
            "Lists user-supplied `.asi` files in the chosen folder. Disable/enable only renames the file to `.asi.disabled` and back. "
            + "No loader is installed, no code is injected, and no online-mode compatibility is claimed. Keep scripts disabled while playing online.",
            true, 11.5));
        _scriptInfo = Ui.Muted("Choose a target folder to scan.", true, 11.5);
        scriptBody.Children.Add(_scriptInfo);
        _scriptPanel = Ui.VStack(6);
        scriptBody.Children.Add(_scriptPanel);
        scriptBody.Children.Add(Ui.Btn("Rescan scripts", RescanTargetScripts, "ghost chip"));
        scriptBody.Children.Add(Ui.Rule(8, 2));
        scriptBody.Children.Add(Ui.Text("Saved script sets", null, true, 12.5));
        _scriptSetCombo = new ComboBox
        {
            PlaceholderText = "No script sets saved yet",
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        AutomationProperties.SetName(_scriptSetCombo, "Saved script set");
        AutomationProperties.SetHelpText(_scriptSetCombo, "Choose a set to apply or delete.");
        scriptBody.Children.Add(_scriptSetCombo);
        var scriptSetRow = new WrapPanel();
        scriptSetRow.Children.Add(Spaced(Ui.BusyBtn("Save current…", SaveScriptSetAsync, "ghost chip",
            "Save the current .asi file names only")));
        scriptSetRow.Children.Add(Spaced(Ui.BusyBtn("Apply set", ApplyScriptSetAsync, "soft chip",
            "Rename files only; no loader is installed")));
        scriptSetRow.Children.Add(Spaced(Ui.BusyBtn("Delete set", DeleteScriptSetAsync, "ghost chip")));
        scriptBody.Children.Add(scriptSetRow);
        scriptBody.Children.Add(Ui.Muted(
            "Applying a set renames only recorded .asi files that still exist; other scripts are untouched. "
            + "Nothing launches automatically. Keep scripts disabled while playing online.",
            true, 10.5));
        root.Children.Add(scriptCard);

        return PageScroller(root);
    }

    private Control BuildTargetContainersTab()
    {
        var root = Ui.VStack(14);

        var (opaqueCard, opaqueBody) = SectionCard("Opaque containers (handoff only)");
        opaqueBody.Children.Add(Ui.Muted(
            "Lists `.rpf`/`.rpf9` and locally registered opaque file types in the chosen folder. "
            + "The manager never opens, decrypts or rebuilds them, launches no tool, and claims no compatibility. "
            + "Use an external explorer of your choice with files you are authorized to inspect.",
            true, 11.5));
        _opaqueInfo = Ui.Muted("Choose a target folder to scan.", true, 11.5);
        opaqueBody.Children.Add(_opaqueInfo);
        _opaquePanel = Ui.VStack(6);
        opaqueBody.Children.Add(_opaquePanel);
        var opaqueRow = new WrapPanel();
        opaqueRow.Children.Add(Spaced(Ui.Btn("Rescan containers", RescanOpaqueContainers, "ghost chip")));
        opaqueRow.Children.Add(Spaced(Ui.BusyBtn("Export list…", ExportOpaqueInventoryAsync, "soft chip")));
        opaqueRow.Children.Add(Spaced(Ui.Btn("Adapters folder",
            () => OpenFolderInExplorer(_viewModel.OpaqueAdaptersDirectory), "ghost chip",
            "Open the folder for data-only extension descriptors")));
        opaqueBody.Children.Add(opaqueRow);
        root.Children.Add(opaqueCard);

        return PageScroller(root);
    }

    /// <summary>
    /// The guard enumerates processes and writes a probe file, so a cached result is reused until
    /// the target changes or the user presses Rescan. Deployment still re-checks in BuildPlan.
    /// </summary>
    private void RescanTarget()
    {
        _guardPath = null;
        RefreshTarget(fullGuard: true);
    }

    /// <summary>
    /// Re-checks the target and refreshes only the visible Target tab. Other tabs refresh when
    /// they are selected, so navigating never runs every scan at once.
    /// </summary>
    private void RefreshTarget(bool fullGuard = false) =>
        Ui.RunGuarded(this, "Target refresh", () => RefreshTargetAsync(fullGuard));

    private async Task RefreshTargetAsync(bool fullGuard)
    {
        if (_refreshing)
        {
            return;
        }

        _refreshing = true;
        try
        {
            await EnsureTargetGuardAsync(fullGuard);
            if (IsActiveTab(Pages.Target, Tabs.TargetFolder))
            {
                await RefreshTargetFolderAsync();
            }
            else if (_tabPages.TryGetValue(Pages.Target, out TabPage? tabPage))
            {
                tabPage.Tabs[tabPage.Active].Refresh();
            }
        }
        finally
        {
            _refreshing = false;
        }
    }

    /// <summary>Runs the folder guard off the UI thread; the process guard only on Rescan.</summary>
    private async Task<TargetGuardResult> EnsureTargetGuardAsync(bool fullGuard)
    {
        string path = _services.Settings.Current.TargetPath.Trim();
        bool hasPath = path.Length > 0 && Directory.Exists(path);
        if (!string.Equals(path, _guardPath, StringComparison.OrdinalIgnoreCase) || fullGuard)
        {
            _guardResult = await Task.Run(() => hasPath
                ? (fullGuard ? TargetGuard.Check(path) : TargetGuard.CheckFolder(path))
                : new TargetGuardResult(false, "", Array.Empty<string>()));
            _guardPath = path;
        }

        return _guardResult;
    }

    private int _folderScan;

    private void RefreshTargetFolder() =>
        Ui.RunGuarded(this, "Target folder", RefreshTargetFolderAsync);

    private async Task RefreshTargetFolderAsync()
    {
        if (_targetPath is null || _targetInfo is null || _targetFolders is null)
        {
            return;
        }

        int scan = ++_folderScan;
        TargetGuardResult guard = await EnsureTargetGuardAsync(false);
        string path = _services.Settings.Current.TargetPath.Trim();
        bool hasPath = path.Length > 0 && Directory.Exists(path);
        _targetPath.Text = path;
        if (!hasPath)
        {
            _targetInfo.Text = path.Length == 0
                ? "No folder selected."
                : "That folder no longer exists.";
            _targetFolders.Text = "Select a folder to inspect its top-level layout.";
            RefreshSavedTargets();
            return;
        }

        _targetInfo.Text = "Scanning…";
        TargetFolderInfo info;
        try
        {
            info = await Task.Run(() => _viewModel.InspectTarget(path));
        }
        catch (Exception exception)
        {
            if (scan == _folderScan && _targetInfo is not null)
            {
                _targetInfo.Text = "Could not scan the folder: " + exception.Message;
            }

            return;
        }

        if (scan != _folderScan || _targetInfo is null || _targetFolders is null)
        {
            return;
        }

        _targetInfo.Text =
            $"{info.TopLevelFiles:N0} file(s) at the top level · {FormatBytes(info.TopLevelBytes)} · {info.Folders.Count} subfolder(s)"
            + FreeSpaceText(path)
            + TrashSizeText()
            + (guard.Allowed ? "" : $"\n⚠ {guard.Message}");

        if (info.Folders.Count == 0)
        {
            _targetFolders.Text = "No subfolders at the top level.";
        }
        else
        {
            var builder = new StringBuilder();
            builder.AppendLine($"{info.Folders.Count} subfolder(s)");
            foreach (string folder in info.Folders)
            {
                builder.AppendLine($"  /{folder}");
            }

            _targetFolders.Text = builder.ToString().TrimEnd();
        }

        RefreshSavedTargets();
    }

    private void RefreshTargetSnapshots()
    {
        SafeRefresh("tree baseline", RefreshTreeBaseline);
        Ui.RunGuarded(this, "Backups", RefreshBackups);
    }

    private void RefreshTargetScripts()
    {
        RefreshScripts();
        SafeRefresh("script sets", RefreshScriptSets);
    }

    private void RescanTargetScripts()
    {
        RescanScripts();
        SafeRefresh("script sets", RefreshScriptSets);
    }

    private void RefreshTargetContainers()
    {
        RefreshOpaqueContainers();
    }

    private static void SafeRefresh(string name, Action action)
    {
        try
        {
            action();
        }
        catch (Exception exception)
        {
            AppLog.Error($"Target section '{name}' failed to refresh.", exception);
        }
    }

    private void RefreshTreeBaseline()
    {
        if (_treeInfo is null)
        {
            return;
        }

        string path = _services.Settings.Current.TargetPath.Trim();
        if (!Directory.Exists(path))
        {
            _treeInfo.Text = "Choose a folder to record or compare a snapshot.";
            return;
        }

        TreeBaselineRecord? record = _viewModel.TreeBaselineFor(path);
        _treeInfo.Text = record is null
            ? "No snapshot for this folder."
            : $"Snapshot: {record.Files.Count:N0} file(s), recorded {record.CreatedAt}.";
    }

    private async Task CaptureTreeBaselineAsync()
    {
        string path = _services.Settings.Current.TargetPath.Trim();
        if (!Directory.Exists(path))
        {
            await Dialogs.Info(this, "Pristine snapshot", "Choose an existing target folder first.");
            return;
        }

        bool confirmed = await Dialogs.Confirm(this, "Record pristine snapshot",
            "Record the current contents of this folder as the trusted baseline? Any earlier snapshot for it is replaced.");
        if (!confirmed)
        {
            return;
        }

        try
        {
            TreeBaselineRecord record = await Task.Run(() => _viewModel.CaptureTreeBaseline(path));
            RefreshTreeBaseline();
            await Dialogs.Info(this, "Snapshot recorded",
                $"{record.Files.Count:N0} file(s) recorded at {record.CreatedAt}. No game files were changed.");
        }
        catch (Exception exception)
        {
            await Dialogs.Info(this, "Could not record snapshot", exception.Message);
        }
    }

    private async Task VerifyTreeBaselineAsync()
    {
        string path = _services.Settings.Current.TargetPath.Trim();
        if (!Directory.Exists(path))
        {
            await Dialogs.Info(this, "Pristine snapshot", "Choose an existing target folder first.");
            return;
        }

        try
        {
            TreeBaselineDiff diff = await Task.Run(() => _viewModel.VerifyTreeBaseline(path));
            if (!diff.HasBaseline)
            {
                await Dialogs.Info(this, "Pristine snapshot", "No snapshot exists for this folder yet.");
                return;
            }

            if (diff.Changes.Count == 0)
            {
                await Dialogs.Info(this, "Folder matches snapshot",
                    $"{diff.Unchanged:N0} file(s) unchanged since {diff.CreatedAt}.");
                return;
            }

            var lines = new StringBuilder();
            lines.AppendLine($"{diff.Changes.Count} difference(s); {diff.Unchanged:N0} unchanged since {diff.CreatedAt}.");
            foreach (TreeBaselineChange change in diff.Changes.Take(40))
            {
                lines.AppendLine($"{change.State,-8} {change.Path}" + (change.Owner is null ? "" : $"  [{change.Owner}]"));
            }

            if (diff.Changes.Count > 40)
            {
                lines.AppendLine($"+{diff.Changes.Count - 40} more. Use: vimm tree verify");
            }

            await Dialogs.Info(this, "Differences from snapshot", lines.ToString().TrimEnd());
        }
        catch (Exception exception)
        {
            await Dialogs.Info(this, "Could not compare", exception.Message);
        }
    }

    private async Task ForgetTreeBaselineAsync()
    {
        string path = _services.Settings.Current.TargetPath.Trim();
        if (!Directory.Exists(path) || _viewModel.TreeBaselineFor(path) is null)
        {
            await Dialogs.Info(this, "Pristine snapshot", "There is no snapshot to forget.");
            return;
        }

        bool confirmed = await Dialogs.Confirm(this, "Forget snapshot",
            "Delete the stored snapshot for this folder? No game files are touched.");
        if (!confirmed)
        {
            return;
        }

        _viewModel.RemoveTreeBaseline(path);
        RefreshTreeBaseline();
    }

    private void RefreshSavedTargets()
    {
        if (_savedTargetsPanel is null)
        {
            return;
        }

        Ui.Clear(_savedTargetsPanel);
        var targets = _services.Settings.Current.SavedTargets;
        if (targets.Count == 0)
        {
            _savedTargetsPanel.Children.Add(Ui.Muted("No saved folders yet. Save a path to keep it here.", true, 11));
            return;
        }

        string current = _services.Settings.Current.TargetPath.Trim();
        foreach (string saved in targets)
        {
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto") };
            row.Children.Add(Ui.Mono(saved, true));

            string path = saved;
            bool isCurrent = string.Equals(path, current, StringComparison.OrdinalIgnoreCase);
            var use = Ui.Btn(
                isCurrent ? "Current" : "Use",
                () =>
                {
                    _services.Settings.Current.TargetPath = path;
                    _services.Settings.Current.RememberTarget(path);
                    _services.Settings.Save();
                    if (_targetPath is not null)
                    {
                        _targetPath.Text = path;
                    }

                    _guardPath = null;
                    RefreshTargetFolder();
                },
                isCurrent ? "soft chip" : "ghost chip");
            use.Margin = new Thickness(10, 0, 6, 0);
            Grid.SetColumn(use, 1);
            row.Children.Add(use);

            var forget = Ui.Btn("Remove", () =>
            {
                _services.Settings.Current.ForgetTarget(path);
                _services.Settings.Save();
                RefreshSavedTargets();
            }, "ghost chip", "Remove from this list only");
            Grid.SetColumn(forget, 2);
            row.Children.Add(forget);
            _savedTargetsPanel.Children.Add(Ui.Panel(row, "tight"));
        }
    }

    private int _scriptScan;
    private string? _scriptCachePath;
    private ScriptScanResult? _scriptCache;

    private void RefreshScripts() =>
        Ui.RunGuarded(this, "Script files", () => RefreshScriptsAsync(force: false));

    private void RescanScripts() =>
        Ui.RunGuarded(this, "Script files", () => RefreshScriptsAsync(force: true));

    private async Task RefreshScriptsAsync(bool force)
    {
        if (_scriptPanel is null || _scriptInfo is null)
        {
            return;
        }

        string path = _services.Settings.Current.TargetPath.Trim();
        if (!force && _scriptCache is { } cached
            && string.Equals(_scriptCachePath, path, StringComparison.OrdinalIgnoreCase))
        {
            RenderScripts(path, cached);
            return;
        }

        int scan = ++_scriptScan;
        _scriptInfo.Text = "Scanning script files…";
        ScriptScanResult result;
        try
        {
            result = await Task.Run(() => _viewModel.ScanScripts(path));
        }
        catch (Exception exception)
        {
            if (scan == _scriptScan && _scriptInfo is not null)
            {
                _scriptInfo.Text = "Could not scan scripts: " + exception.Message;
            }

            return;
        }

        if (scan != _scriptScan || _scriptPanel is null || _scriptInfo is null)
        {
            return;
        }

        _scriptCachePath = path;
        _scriptCache = result;
        RenderScripts(path, result);
    }

    private void RenderScripts(string path, ScriptScanResult result)
    {
        if (_scriptPanel is null || _scriptInfo is null)
        {
            return;
        }

        Ui.Clear(_scriptPanel);
        _scriptInfo.Text = result.Message;
        if (!Directory.Exists(path))
        {
            return;
        }

        foreach (ScriptFileEntry script in result.Files.Take(40))
        {
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
            row.Children.Add(Ui.Mono($"{script.RelativePath} · {FormatBytes(script.Bytes)}", true));
            string relative = script.RelativePath;
            bool enable = !script.Enabled;
            var toggle = Ui.Btn(
                enable ? "Enable" : "Disable",
                () =>
                {
                    _viewModel.SetScriptEnabled(path, relative, enable);
                    RescanScripts();
                },
                enable ? "ghost chip" : "soft chip",
                enable ? "Rename .asi.disabled back to .asi" : "Rename .asi to .asi.disabled");
            toggle.Margin = new Thickness(10, 0, 0, 0);
            Grid.SetColumn(toggle, 1);
            row.Children.Add(toggle);
            _scriptPanel.Children.Add(row);
        }

        if (result.Files.Count > 40)
        {
            _scriptPanel.Children.Add(Ui.Muted($"+{result.Files.Count - 40} more script file(s).", true, 11));
        }
    }

    private void RefreshScriptSets()
    {
        if (_scriptSetCombo is null)
        {
            return;
        }

        string? selected = (_scriptSetCombo.SelectedItem as ScriptSet)?.Name;
        IReadOnlyList<ScriptSet> sets = _viewModel.ScriptSets();
        _scriptSetCombo.Items.Clear();
        foreach (ScriptSet set in sets)
        {
            _scriptSetCombo.Items.Add(set);
        }

        if (selected is not null)
        {
            _scriptSetCombo.SelectedItem = sets.FirstOrDefault(set =>
                string.Equals(set.Name, selected, StringComparison.OrdinalIgnoreCase));
        }
    }

    private async Task SaveScriptSetAsync()
    {
        string path = _services.Settings.Current.TargetPath.Trim();
        if (!Directory.Exists(path))
        {
            await Dialogs.Info(this, "Script sets", "Choose an existing target folder first.");
            return;
        }

        string? name = await Dialogs.Prompt(this, "Save script set",
            "Name for the current .asi enabled/disabled state:", "");
        if (string.IsNullOrWhiteSpace(name))
        {
            return;
        }

        try
        {
            ScriptSet set = _viewModel.SaveScriptSet(name, path);
            RefreshScriptSets();
            await Dialogs.Info(this, "Script sets",
                $"Saved “{set.Name}” with {set.Files.Count} script file state(s).\nNo script bytes were copied.");
        }
        catch (PackageException exception)
        {
            await Dialogs.Info(this, "Script sets", exception.Message);
        }
    }

    private async Task ApplyScriptSetAsync()
    {
        if (_scriptSetCombo?.SelectedItem is not ScriptSet set)
        {
            await Dialogs.Info(this, "Script sets", "Choose a saved script set first.");
            return;
        }

        string path = _services.Settings.Current.TargetPath.Trim();
        if (!Directory.Exists(path))
        {
            await Dialogs.Info(this, "Script sets", "Choose an existing target folder first.");
            return;
        }

        bool confirmed = await Dialogs.Confirm(this, "Apply script set",
            $"Rename user-supplied .asi files in {path} to match “{set.Name}”?\n\n"
            + "This only renames files between .asi and .asi.disabled. It does not install a loader, "
            + "inject code, or check online-mode rules. Keep scripts disabled while playing online.",
            "Apply");
        if (!confirmed)
        {
            return;
        }

        try
        {
            ScriptSetResult result = _viewModel.ApplyScriptSet(set, path);
            RescanScripts();
            string details = result.Errors.Count == 0
                ? ""
                : "\n\n" + string.Join("\n", result.Errors.Take(8));
            await Dialogs.Info(this, "Script sets", result.Message + details);
        }
        catch (PackageException exception)
        {
            await Dialogs.Info(this, "Script sets", exception.Message);
        }
    }

    private async Task DeleteScriptSetAsync()
    {
        if (_scriptSetCombo?.SelectedItem is not ScriptSet set)
        {
            await Dialogs.Info(this, "Script sets", "Choose a saved script set first.");
            return;
        }

        bool confirmed = await Dialogs.Confirm(this, "Delete script set",
            $"Remove the saved script set “{set.Name}”? Files in the target folder are not changed.",
            "Delete", true);
        if (!confirmed)
        {
            return;
        }

        _viewModel.DeleteScriptSet(set);
        RefreshScriptSets();
    }

    private int _opaqueScan;
    private string? _opaqueCachePath;
    private OpaqueContainerScan? _opaqueCache;

    private void RefreshOpaqueContainers() =>
        Ui.RunGuarded(this, "Opaque containers", () => RefreshOpaqueContainersAsync(force: false));

    private void RescanOpaqueContainers() =>
        Ui.RunGuarded(this, "Opaque containers", () => RefreshOpaqueContainersAsync(force: true));

    private async Task RefreshOpaqueContainersAsync(bool force)
    {
        if (_opaquePanel is null || _opaqueInfo is null)
        {
            return;
        }

        string path = _services.Settings.Current.TargetPath.Trim();
        if (!force && _opaqueCache is { } cached
            && string.Equals(_opaqueCachePath, path, StringComparison.OrdinalIgnoreCase))
        {
            RenderOpaqueContainers(cached);
            return;
        }

        int scan = ++_opaqueScan;
        _opaqueInfo.Text = "Scanning opaque containers…";
        OpaqueContainerScan result;
        try
        {
            result = await Task.Run(() => _viewModel.ScanOpaqueContainers(path));
        }
        catch (Exception exception)
        {
            if (scan == _opaqueScan && _opaqueInfo is not null)
            {
                _opaqueInfo.Text = "Could not scan containers: " + exception.Message;
            }

            return;
        }

        if (scan != _opaqueScan || _opaquePanel is null || _opaqueInfo is null)
        {
            return;
        }

        _opaqueCachePath = path;
        _opaqueCache = result;
        RenderOpaqueContainers(result);
    }

    private void RenderOpaqueContainers(OpaqueContainerScan result)
    {
        if (_opaquePanel is null || _opaqueInfo is null)
        {
            return;
        }

        Ui.Clear(_opaquePanel);
        _opaqueInfo.Text = result.Message;
        if (result.Errors.Count > 0)
        {
            _opaqueInfo.Text += "\n" + string.Join("\n", result.Errors.Take(3));
        }

        foreach (OpaqueContainerEntry entry in result.Files.Take(40))
        {
            string full = Path.Combine(result.Path, entry.RelativePath.Replace('/', Path.DirectorySeparatorChar));
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto") };
            row.Children.Add(Ui.Mono(
                $"{entry.RelativePath} · {FormatBytes(entry.Bytes)} · {entry.AdapterName}", true));

            var copy = Ui.Btn("Copy", () =>
            {
                if (TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard)
                {
                    _ = clipboard.SetTextAsync(full);
                }
            }, "ghost chip", "Copy the full path for an external tool");
            copy.Margin = new Thickness(8, 0, 0, 0);
            Grid.SetColumn(copy, 1);
            row.Children.Add(copy);

            var open = Ui.Btn("Open", () => RevealInExplorer(full), "ghost chip",
                "Reveal this whole file in File Explorer");
            open.Margin = new Thickness(6, 0, 0, 0);
            Grid.SetColumn(open, 2);
            row.Children.Add(open);

            _opaquePanel.Children.Add(row);
        }

        if (result.Files.Count > 40)
        {
            _opaquePanel.Children.Add(Ui.Muted(
                $"+{result.Files.Count - 40} more opaque container(s). Export the list for the full inventory.",
                true, 11));
        }
    }

    private async Task ExportOpaqueInventoryAsync()
    {
        string path = _services.Settings.Current.TargetPath.Trim();
        if (path.Length == 0 || !Directory.Exists(path))
        {
            await Dialogs.Info(this, "Opaque containers", "Choose an existing target folder first.");
            return;
        }

        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Export opaque container inventory",
            SuggestedFileName = "opaque-containers.json",
            DefaultExtension = "json",
            FileTypeChoices = new[]
            {
                new FilePickerFileType("JSON inventory") { Patterns = new[] { "*.json" } },
            },
        });

        string? destination = file?.TryGetLocalPath();
        if (destination is null)
        {
            return;
        }

        try
        {
            var (saved, count) = await Task.Run(() =>
            {
                OpaqueContainerScan scan = _viewModel.ScanOpaqueContainers(path);
                string savedPath = _viewModel.ExportOpaqueManifest(destination, scan);
                return (savedPath, scan.Files.Count);
            });
            await Dialogs.Info(this, "Opaque containers",
                $"Saved {count} entry/entries to\n{saved}\n\nThis file contains paths and sizes only.");
        }
        catch (Exception exception) when (exception is PackageException or IOException
            or UnauthorizedAccessException)
        {
            await Dialogs.Info(this, "Opaque containers", exception.Message);
        }
    }

    private string? _backupCacheRoot;
    private string? _backupCacheText;

    private Task RefreshBackups() => RefreshBackupsAsync(force: false);

    private Task RescanBackups() => RefreshBackupsAsync(force: true);

    /// <summary>
    /// Real backup inventory: what would be restored if mods were unloaded right now. The
    /// recursive walk runs off the UI thread, is bounded, and is cached until Rescan or a
    /// workspace change, so revisiting the tab does not re-walk a large backup store.
    /// </summary>
    private async Task RefreshBackupsAsync(bool force)
    {
        if (_backupsInfo is null)
        {
            return;
        }

        string root = _services.BackupsDir;
        if (!force
            && string.Equals(_backupCacheRoot, root, StringComparison.OrdinalIgnoreCase)
            && _backupCacheText is not null)
        {
            _backupsInfo.Text = _backupCacheText;
            return;
        }

        int scan = ++_backupScan;
        if (!Directory.Exists(root))
        {
            _backupsInfo.Text = "No backups yet.";
            _backupCacheRoot = root;
            _backupCacheText = _backupsInfo.Text;
            return;
        }

        _backupsInfo.Text = "Scanning backups…";
        BackupStats stats;
        try
        {
            stats = await Task.Run(() => ScanBackups(root));
        }
        catch (Exception exception)
        {
            if (scan == _backupScan)
            {
                _backupsInfo.Text = "Backups folder could not be scanned.";
            }

            AppLog.Warn("Backup scan failed: " + exception.Message);
            return;
        }

        if (scan != _backupScan || _backupsInfo is null)
        {
            return;
        }

        string summary = stats.Files == 0
            ? "No backups yet. Originals are copied here before any file is replaced."
            : $"{stats.Installs} install(s) · "
              + (stats.Truncated ? "200,000+ files" : $"{stats.Files:N0} file(s)")
              + $" · {FormatBytes(stats.Bytes)}"
              + FreeSpaceText(root)
              + (stats.Newest == DateTime.MinValue
                  ? ""
                  : $"\nNewest {stats.Newest.ToLocalTime():yyyy-MM-dd HH:mm}");
        _backupsInfo.Text = summary;
        _backupCacheRoot = root;
        _backupCacheText = summary;
    }

    /// <summary>
    /// Drops cached folder scans. Called after any library/deployment change so the next visit
    /// rescans, while plain navigation reuses the cache.
    /// </summary>
    private void InvalidateTargetScanCaches()
    {
        _scriptCachePath = null;
        _scriptCache = null;
        _opaqueCachePath = null;
        _opaqueCache = null;
        _backupCacheRoot = null;
        _backupCacheText = null;
    }

    private sealed record BackupStats(int Installs, long Files, long Bytes, DateTime Newest, bool Truncated);

    private static BackupStats ScanBackups(string root)
    {
        int installs = 0;
        try
        {
            installs = Directory.EnumerateDirectories(root).Count();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // The file walk below still reports what it can read.
        }

        long files = 0;
        long bytes = 0;
        DateTime newest = DateTime.MinValue;
        bool truncated = false;
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true,
            // Never follow a junction or symlink out of the backup folder.
            AttributesToSkip = FileAttributes.ReparsePoint,
            ReturnSpecialDirectories = false,
        };

        try
        {
            foreach (string file in Directory.EnumerateFiles(root, "*", options))
            {
                files++;
                if (files > 200_000)
                {
                    truncated = true;
                    break;
                }

                try
                {
                    var info = new FileInfo(file);
                    bytes += info.Length;
                    if (info.LastWriteTimeUtc > newest)
                    {
                        newest = info.LastWriteTimeUtc;
                    }
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    // A locked backup still counts as a file.
                }
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Return what was counted so far.
        }

        return new BackupStats(installs, files, bytes, newest, truncated);
    }

    private string TrashSizeText()
    {
        try
        {
            var trash = _viewModel.Trash();
            return trash.Count == 0
                ? ""
                : $" · bin {FormatBytes(trash.Sum(entry => entry.Bytes))} ({trash.Count})";
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return "";
        }
    }

    private static string FreeSpaceText(string path)
    {
        try
        {
            string? volume = Path.GetPathRoot(Path.GetFullPath(path));
            if (volume is null)
            {
                return "";
            }

            var drive = new DriveInfo(volume);
            return drive.IsReady ? $" · {FormatBytes(drive.AvailableFreeSpace)} free" : "";
        }
        catch (Exception exception) when (exception is ArgumentException or IOException or UnauthorizedAccessException)
        {
            return "";
        }
    }

    private static string FormatBytes(long bytes)
    {
        if (bytes < 1024)
        {
            return $"{bytes:N0} B";
        }

        if (bytes < 1024 * 1024)
        {
            return $"{bytes / 1024.0:N1} KB";
        }

        if (bytes < 1024L * 1024 * 1024)
        {
            return $"{bytes / (1024.0 * 1024.0):N1} MB";
        }

        return $"{bytes / (1024.0 * 1024.0 * 1024.0):N2} GB";
    }
}
