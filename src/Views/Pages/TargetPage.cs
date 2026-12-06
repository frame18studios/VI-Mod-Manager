using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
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
    private TextBlock _gameInfo = null!;
    private Button _gameInstallButton = null!;
    private Button _gameLaunchButton = null!;
    private Button _gameModeButton = null!;
    private Button _gameRemoveButton = null!;
    private Button _gameSafeModeButton = null!;
    private Button _gameOrderButton = null!;
    private Button _gameBuildButton = null!;

    private Control BuildTargetPage()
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

        var (gameCard, gameBody) = SectionCard("Game integration");
        gameBody.Children.Add(Ui.Muted(
            "Darner loads winmm.dll from the game folder. VIMM installs its loader under that host name "
            + "and keeps its config and log in the VIMM folder. "
            + "Game data and .asi files are never changed here.",
            true, 11.5));
        _gameInfo = Ui.Muted("Choose a game folder to detect the compatibility layer.", true, 11.5);
        gameBody.Children.Add(_gameInfo);
        var gameRow = new WrapPanel();
        _gameLaunchButton = Ui.BusyBtn("Launch Darner", LaunchGameAsync, "primary chip",
            "Start the game from this folder (explicit, never automatic)");
        gameRow.Children.Add(Spaced(_gameLaunchButton));
        _gameInstallButton = Ui.BusyBtn("Install loader", InstallGameLoaderAsync, "soft chip",
            "Copy the loader in as winmm.dll; starts in probe mode");
        gameRow.Children.Add(Spaced(_gameInstallButton));
        _gameModeButton = Ui.BusyBtn("Probe only", ToggleGameLoaderModeAsync, "ghost chip",
            "Switch between listing .asi files and loading them");
        gameRow.Children.Add(Spaced(_gameModeButton));
        _gameRemoveButton = Ui.BusyBtn("Remove", RemoveGameLoaderAsync, "ghost chip",
            "Remove the winmm.dll loader and the generated config");
        gameRow.Children.Add(Spaced(_gameRemoveButton));
        gameRow.Children.Add(Spaced(Ui.BusyBtn("View log", ShowGameLoaderLogAsync, "ghost chip",
            "Read the loader's last run from this game folder")));
        _gameSafeModeButton = Ui.BusyBtn("Safe mode", ToggleGameSafeModeAsync, "ghost chip",
            "Skip every .asi on the next run while keeping the loader installed");
        gameRow.Children.Add(Spaced(_gameSafeModeButton));
        _gameOrderButton = Ui.BusyBtn("Load order", EditGameLoadOrderAsync, "ghost chip",
            "Pin which .asi files load first");
        gameRow.Children.Add(Spaced(_gameOrderButton));
        _gameBuildButton = Ui.BusyBtn("Label build", LabelGameBuildAsync, "ghost chip",
            "Give this game executable a version name for compatibility checks");
        gameRow.Children.Add(Spaced(_gameBuildButton));
        gameRow.Children.Add(Spaced(Ui.BusyBtn("Sessions", ShowGameSessions, "ghost chip",
            "Local record of loader changes")));
        gameBody.Children.Add(gameRow);
        gameBody.Children.Add(Ui.Muted(
            "Probe writes a log but runs nothing. Loading executes each .asi inside Darner; "
            + "close Darner before installing or removing.", true, 10.5));
        root.Children.Add(gameCard);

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

        var (savedCard, savedBody) = SectionCard("Saved folders");
        savedBody.Children.Add(Ui.Muted("Switch between folders you have saved. Paths stay on this computer.", false, 10.5));
        _savedTargetsPanel = Ui.VStack(6);
        savedBody.Children.Add(_savedTargetsPanel);
        root.Children.Add(savedCard);

        var (scriptCard, scriptBody) = SectionCard("Script files (file-only)");
        scriptBody.Children.Add(Ui.Muted(
            "Lists user-supplied `.asi` files in the chosen folder. Disable/enable only renames the file to `.asi.disabled` and back. "
            + "No loader is installed, no code is injected, and no online-mode compatibility is claimed. Keep scripts disabled while playing online.",
            true, 11.5));
        _scriptInfo = Ui.Muted("Choose a target folder to scan.", true, 11.5);
        scriptBody.Children.Add(_scriptInfo);
        _scriptPanel = Ui.VStack(6);
        scriptBody.Children.Add(_scriptPanel);
        scriptBody.Children.Add(Ui.Btn("Rescan scripts", RefreshScripts, "ghost chip"));
        scriptBody.Children.Add(Ui.Rule(8, 2));
        scriptBody.Children.Add(Ui.Text("Saved script sets", null, true, 12.5));
        _scriptSetCombo = new ComboBox
        {
            PlaceholderText = "No script sets saved yet",
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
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
        opaqueRow.Children.Add(Spaced(Ui.Btn("Rescan containers", RefreshOpaqueContainers, "ghost chip")));
        opaqueRow.Children.Add(Spaced(Ui.BusyBtn("Export list…", ExportOpaqueInventoryAsync, "soft chip")));
        opaqueRow.Children.Add(Spaced(Ui.Btn("Adapters folder",
            () => OpenFolderInExplorer(_viewModel.OpaqueAdaptersDirectory), "ghost chip",
            "Open the folder for data-only extension descriptors")));
        opaqueBody.Children.Add(opaqueRow);
        root.Children.Add(opaqueCard);

        var lower = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*") };

        var contentsBody = Ui.VStack(10);
        contentsBody.Children.Add(Ui.SectionHeader("Directory preview"));
        _targetFolders = Ui.Mono("Select a folder to see its top-level layout.", true);
        contentsBody.Children.Add(Ui.Inset(_targetFolders, new Thickness(16)));
        lower.Children.Add(Ui.Panel(contentsBody, "panel"));

        var backupsBody = Ui.VStack(10);
        var backupsHeader = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto") };
        backupsHeader.Children.Add(Ui.H2("Backups"));
        var openBackups = Ui.Btn("Open", () => OpenFolderInExplorer(_services.BackupsDir), "soft chip",
            "Open the backups folder");
        openBackups.Margin = new Thickness(8, 0, 0, 0);
        Grid.SetColumn(openBackups, 1);
        backupsHeader.Children.Add(openBackups);
        var rescanBackups = Ui.Btn("Rescan", RefreshBackups, "ghost chip");
        rescanBackups.Margin = new Thickness(6, 0, 0, 0);
        Grid.SetColumn(rescanBackups, 2);
        backupsHeader.Children.Add(rescanBackups);
        backupsBody.Children.Add(backupsHeader);

        _backupsInfo = Ui.Muted("Scanning…", true, 11.5);
        backupsBody.Children.Add(Ui.Inset(_backupsInfo, new Thickness(16)));

        var backups = Ui.Panel(backupsBody, "panel-soft");
        backups.Margin = new Thickness(16, 0, 0, 0);
        Grid.SetColumn(backups, 1);
        lower.Children.Add(backups);

        root.Children.Add(lower);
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
    /// Rebuilds the Target page. Page refresh uses a cheap folder check; the full process guard
    /// runs only on an explicit Rescan or before a destructive action. Each section is isolated so
    /// one failing scan cannot crash the app.
    /// </summary>
    private void RefreshTarget(bool fullGuard = false)
    {
        if (_refreshing)
        {
            return;
        }

        _refreshing = true;
        try
        {
            RefreshTargetCore(fullGuard);
        }
        catch (Exception exception)
        {
            AppLog.Error("Target page refresh failed.", exception);
        }
        finally
        {
            _refreshing = false;
        }
    }

    private void RefreshTargetCore(bool fullGuard)
    {
        string path = _services.Settings.Current.TargetPath.Trim();
        bool hasPath = path.Length > 0 && Directory.Exists(path);
        TargetGuardResult guard;
        if (!string.Equals(path, _guardPath, StringComparison.OrdinalIgnoreCase) || fullGuard)
        {
            guard = hasPath
                ? (fullGuard ? TargetGuard.Check(path) : TargetGuard.CheckFolder(path))
                : new TargetGuardResult(false, "", Array.Empty<string>());
            _guardPath = path;
            _guardResult = guard;
        }
        else
        {
            guard = _guardResult;
        }

        bool usable = hasPath && guard.Allowed;

        _targetChip.Text = !hasPath ? "NO TARGET" : guard.Allowed ? "TARGET READY" : "TARGET BLOCKED";
        _targetChip.Foreground = Ui.Brush(usable ? "GoodBrush" : "MutedBrush");
        _targetChipBorder.Background = Ui.Brush(usable ? "GoodSoftBrush" : "PanelBrush");
        _targetChipBorder.BorderBrush = Ui.Brush(usable ? "GoodBrush" : "LineStrongBrush");
        _sideTargetPath.Text = hasPath ? path : "Not set";
        _statusDot.Background = Ui.Brush(usable ? "GoodBrush" : "MutedBrush");

        if (_pageIndex != 4 || _targetPath is null || _targetInfo is null || _targetFolders is null)
        {
            return;
        }

        if (!hasPath)
        {
            _targetPath.Text = path;
            _targetInfo.Text = path.Length == 0
                ? "No folder selected."
                : "That folder no longer exists.";
            _targetFolders.Text = "Select a folder to inspect its top-level layout.";
        }
        else
        {
            _targetPath.Text = path;
            TargetFolderInfo info = _viewModel.InspectTarget(path);
            _targetInfo.Text =
                $"{info.TopLevelFiles:N0} file(s) at the top level · {FormatBytes(info.TopLevelBytes)} · {info.Folders.Count} subfolder(s)"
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
        }

        SafeRefresh("backups", RefreshBackups);
        SafeRefresh("scripts", RefreshScripts);
        SafeRefresh("script sets", RefreshScriptSets);
        SafeRefresh("opaque containers", RefreshOpaqueContainers);
        SafeRefresh("tree baseline", RefreshTreeBaseline);
        SafeRefresh("saved targets", RefreshSavedTargets);
        SafeRefresh("game integration", RefreshGameIntegration);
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
                    _targetPath.Text = path;
                    _guardPath = null;
                    RefreshTarget();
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

    private void RefreshScripts()
    {
        if (_scriptPanel is null || _scriptInfo is null)
        {
            return;
        }

        Ui.Clear(_scriptPanel);
        string path = _services.Settings.Current.TargetPath.Trim();
        ScriptScanResult result = _viewModel.ScanScripts(path);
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
                    RefreshScripts();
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
            RefreshScripts();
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

    private void RefreshOpaqueContainers()
    {
        if (_opaquePanel is null || _opaqueInfo is null)
        {
            return;
        }

        Ui.Clear(_opaquePanel);
        string path = _services.Settings.Current.TargetPath.Trim();
        OpaqueContainerScan result = _viewModel.ScanOpaqueContainers(path);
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
        OpaqueContainerScan scan = _viewModel.ScanOpaqueContainers(path);
        if (scan.Path.Length == 0)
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
            string saved = _viewModel.ExportOpaqueManifest(destination, scan);
            await Dialogs.Info(this, "Opaque containers",
                $"Saved {scan.Files.Count} entry/entries to\n{saved}\n\nThis file contains paths and sizes only.");
        }
        catch (Exception exception) when (exception is PackageException or IOException
            or UnauthorizedAccessException)
        {
            await Dialogs.Info(this, "Opaque containers", exception.Message);
        }
    }

    /// <summary>
    /// Real backup inventory: what would be restored if packages were unloaded right now. The
    /// recursive walk runs off the UI thread and is bounded, so a large backup store cannot freeze
    /// or crash the window.
    /// </summary>
    private async void RefreshBackups()
    {
        if (_backupsInfo is null)
        {
            return;
        }

        int scan = ++_backupScan;
        string root = _services.BackupsDir;
        if (!Directory.Exists(root))
        {
            _backupsInfo.Text = "No backups yet.";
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

        try
        {
            if (scan != _backupScan || _backupsInfo is null)
            {
                return;
            }

            if (stats.Files == 0)
            {
                _backupsInfo.Text = "No backups yet. Originals are copied here before any file is replaced.";
                return;
            }

            string size = stats.Truncated ? "200,000+ files" : $"{stats.Files:N0} file(s)";
            _backupsInfo.Text =
                $"{stats.Installs} install(s) · {size} · {FormatBytes(stats.Bytes)}"
                + (stats.Newest == DateTime.MinValue ? "" : $"\nNewest {stats.Newest.ToLocalTime():yyyy-MM-dd HH:mm}");
        }
        catch (Exception exception)
        {
            // An async void method must never let an exception escape and crash the app.
            AppLog.Error("Backup summary could not be displayed.", exception);
        }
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

    private void RefreshGameIntegration()
    {
        if (_gameInfo is null || _gameInstallButton is null || _gameModeButton is null
            || _gameRemoveButton is null || _gameSafeModeButton is null || _gameOrderButton is null
            || _gameLaunchButton is null || _gameBuildButton is null)
        {
            return;
        }

        string path = Settings.TargetPath.Trim();
        AsiLoaderStatus status = _viewModel.GameLoaderStatus(path);
        AsiConfig config = _viewModel.GameConfig(path);
        IReadOnlyList<AsiPluginInfo> plugins = status.GameDetected
            ? _viewModel.GamePlugins(path)
            : Array.Empty<AsiPluginInfo>();
        AsiLogSummary log = status.GameDetected
            ? _viewModel.GameLogSummary(path)
            : new AsiLogSummary(0, 0, "", Array.Empty<string>());
        bool gameChanged = status.GameDetected && _viewModel.GameChangedSinceLastSession(path);

        var lines = new List<string> { status.Message };
        bool running = status.GameDetected && _viewModel.GameRunning(path);
        if (status.GameDetected)
        {
            if (running)
            {
                lines.Add("Darner is running; loader files are locked until it closes.");
            }

            lines.Add(
                $"{plugins.Count} plugin(s) · {plugins.Count(p => p.Enabled)} enabled · "
                + $"{(config.SafeMode ? "safe mode" : config.ProbeMode ? "probe" : "loading")}");
            if (log.Loaded > 0 || log.Failed > 0)
            {
                lines.Add($"Last log: {log.Loaded} loaded, {log.Failed} failed"
                    + (log.LastFinished.Length == 0 ? "" : $" · {log.LastFinished}"));
            }

            GameBuildRecord? build = _viewModel.GameBuild(path);
            if (build is not null)
            {
                lines.Add("Game build: " + (build.Label.Length > 0 ? build.Label : build.HashPrefix));
            }

            int mismatches = _viewModel.GameCompatibility(path).Count(item => item.State == "mismatch");
            if (mismatches > 0)
            {
                lines.Add($"⚠ {mismatches} package(s) declare a different game version than this build.");
            }

            if (gameChanged)
            {
                lines.Add("⚠ The game executable changed since the last recorded session (possible update).");
            }
        }

        if (path.Length > 0 && Directory.Exists(path))
        {
            GameSessionRecord? latest = _viewModel.GameSessions(path).FirstOrDefault();
            if (latest is not null)
            {
                lines.Add($"Last change {latest.At}: {latest.Mode}");
            }
        }

        _gameInfo.Text = string.Join("\n", lines);

        bool installed = status.LoaderPresent && status.LoaderMatches;
        _gameLaunchButton.IsEnabled = status.GameDetected && !running;
        _gameInstallButton.IsEnabled = status.GameDetected && !installed;
        _gameModeButton.IsEnabled = installed;
        _gameModeButton.Content = status.ProbeMode ? "Probe only" : "Loading on";
        _gameRemoveButton.IsEnabled = status.LoaderPresent || status.ConfigPresent;
        _gameSafeModeButton.IsEnabled = installed;
        _gameSafeModeButton.Content = config.SafeMode ? "Safe mode: on" : "Safe mode: off";
        _gameOrderButton.IsEnabled = status.GameDetected;
        _gameBuildButton.IsEnabled = status.GameDetected;
    }

    private async Task LabelGameBuildAsync()
    {
        string path = Settings.TargetPath.Trim();
        GameFingerprint? fingerprint = _viewModel.GameFingerprint(path);
        if (fingerprint is null)
        {
            await Dialogs.Info(this, "Game build", "The game executable could not be identified yet.");
            return;
        }

        GameBuildRecord? existing = _viewModel.GameBuild(path);
        string? label = await Dialogs.Prompt(
            this,
            "Label game build",
            $"Version name for {fingerprint.Executable} ({fingerprint.HashPrefix}):",
            existing?.Label ?? "");
        if (string.IsNullOrWhiteSpace(label))
        {
            return;
        }

        _viewModel.LabelGameBuild(path, label.Trim());
        RefreshGameIntegration();
    }

    private async Task LaunchGameAsync()
    {
        string path = Settings.TargetPath.Trim();
        GameDetection detection = _viewModel.DetectGame(path);
        if (!detection.IsGameFolder)
        {
            await Dialogs.Info(this, "Game integration", detection.Message);
            return;
        }

        if (_viewModel.GameRunning(path))
        {
            await Dialogs.Info(this, "Game integration", "Darner is already running.");
            return;
        }

        bool confirmed = await Dialogs.Confirm(
            this,
            "Launch Darner",
            $"Start {Path.GetFileName(detection.LauncherPath ?? "darner.exe")} from\n{path}?\n\n"
            + "This starts the game process, not a mod. The manager never launches it automatically.",
            confirmText: "Launch");
        if (!confirmed)
        {
            return;
        }

        try
        {
            GameLaunchResult result = await Task.Run(() => _viewModel.LaunchGame(path));
            RefreshGameIntegration();
            await Dialogs.Info(this, "Game started",
                $"{Path.GetFileName(result.Executable)} started (process {result.ProcessId}).");
        }
        catch (Exception exception) when (
            exception is PackageException or IOException or UnauthorizedAccessException
                or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            await Dialogs.Info(this, "Could not launch the game", exception.Message);
        }
    }

    private async Task InstallGameLoaderAsync()
    {        string path = Settings.TargetPath.Trim();
        GamePreflightReport report = _viewModel.GamePreflight(path);
        if (!report.Status.GameDetected)
        {
            await Dialogs.Info(this, "Game integration", report.Message);
            return;
        }

        if (!report.Ready)
        {
            await Dialogs.Info(this, "Game integration blocked", report.Message);
            return;
        }

        bool confirmed = await Dialogs.Confirm(this, "Install VIMM loader",
            $"Write the VIMM loader as {report.Status.HostName} into\n{path}?\n\n"
            + $"{report.Plugins.Count} .asi file(s) found. It starts in probe mode: it lists them and runs none. "
            + "No game data is changed.",
            "Install");
        if (!confirmed)
        {
            return;
        }

        try
        {
            AsiLoaderInstallResult result = await Task.Run(() =>
                _viewModel.InstallGameLoader(path, AsiLoadMode.Probe));
            RefreshGameIntegration();
            await Dialogs.Info(this, "Loader installed",
                $"{result.HostName} · SHA-256 {result.LoaderSha256[..16]}…\n\n"
                + "Start Darner once, then use View log. Probe mode runs no .asi file.");
        }
        catch (Exception exception) when (exception is PackageException or IOException or UnauthorizedAccessException)
        {
            await Dialogs.Info(this, "Could not install loader", exception.Message);
        }
    }

    private async Task ToggleGameSafeModeAsync()
    {
        string path = Settings.TargetPath.Trim();
        GamePreflightReport report = _viewModel.GamePreflight(path);
        if (!report.Status.LoaderPresent || !report.Status.LoaderMatches)
        {
            await Dialogs.Info(this, "Game integration", "Install the loader first.");
            return;
        }

        bool enable = !report.Config.SafeMode;
        bool confirmed = await Dialogs.Confirm(
            this,
            enable ? "Enable safe mode" : "Disable safe mode",
            enable
                ? "Skip every .asi on the next run? The loader stays installed and only logs them."
                : "Load .asi files again on the next run?",
            enable ? "Enable" : "Disable");
        if (!confirmed)
        {
            return;
        }

        try
        {
            await Task.Run(() => _viewModel.SaveGameLoaderConfig(path, enable, report.Config.DelayMs));
            RefreshGameIntegration();
        }
        catch (Exception exception) when (exception is PackageException or IOException or UnauthorizedAccessException)
        {
            await Dialogs.Info(this, "Could not save loader config", exception.Message);
        }
    }

    private async Task EditGameLoadOrderAsync()
    {
        string path = Settings.TargetPath.Trim();
        GamePreflightReport report = _viewModel.GamePreflight(path);
        if (!report.Status.GameDetected)
        {
            await Dialogs.Info(this, "Game integration", report.Message);
            return;
        }

        IReadOnlyList<string> current = _viewModel.GameLoadOrder(path);
        string? text = await Dialogs.PromptMultiline(
            this,
            "ASI load order",
            "One .asi file name per line. Listed files load first, in this order; "
            + "everything else follows alphabetically. Comments start with #.",
            string.Join(Environment.NewLine, current));
        if (text is null)
        {
            return;
        }

        try
        {
            await Task.Run(() => _viewModel.SaveGameLoadOrder(path, text.Split('\n')));
            RefreshGameIntegration();
        }
        catch (Exception exception) when (exception is PackageException or IOException or UnauthorizedAccessException)
        {
            await Dialogs.Info(this, "Could not save load order", exception.Message);
        }
    }

    private async Task ShowGameSessions()
    {
        string path = Settings.TargetPath.Trim();
        IReadOnlyList<GameSessionRecord> sessions = _viewModel.GameSessions(path);
        if (sessions.Count == 0)
        {
            await Dialogs.Info(this, "Loader sessions",
                "No loader changes recorded for this folder yet.");
            return;
        }

        string body = string.Join(Environment.NewLine, sessions.Take(20).Select(record =>
            $"{record.At} · {record.Mode} · {record.Detail}"
            + (record.GameExecutable.Length == 0 ? "" : $" · {record.GameExecutable}")));
        await Dialogs.Info(this, "Loader sessions", body);
    }

    private async Task ToggleGameLoaderModeAsync()
    {
        string path = Settings.TargetPath.Trim();
        AsiLoaderStatus status = _viewModel.GameLoaderStatus(path);
        bool enable = status.ProbeMode;
        if (!status.LoaderPresent)
        {
            await Dialogs.Info(this, "Game integration", "Install the loader first.");
            return;
        }

        bool confirmed = await Dialogs.Confirm(this,
            enable ? "Enable .asi loading" : "Probe only",
            enable
                ? "Load every .asi in this folder the next time Darner starts?\n\n"
                  + "Each .asi is native code and runs inside Darner. Offline use only."
                : "Stop loading .asi files? The loader stays installed and only lists them.",
            enable ? "Enable" : "Probe only");
        if (!confirmed)
        {
            return;
        }

        try
        {
            await Task.Run(() => _viewModel.SetGameLoaderMode(path,
                enable ? AsiLoadMode.Load : AsiLoadMode.Probe));
            RefreshGameIntegration();
        }
        catch (Exception exception) when (exception is PackageException or IOException or UnauthorizedAccessException)
        {
            await Dialogs.Info(this, "Could not change loader mode", exception.Message);
        }
    }

    private async Task RemoveGameLoaderAsync()
    {
        string path = Settings.TargetPath.Trim();
        bool confirmed = await Dialogs.Confirm(this, "Remove VIMM loader",
            "Remove winmm.dll and the loader config?\n\n"
            + "The VIMM folder (log and app data), .asi files and everything else are kept.",
            "Remove", true);
        if (!confirmed)
        {
            return;
        }

        try
        {
            AsiLoaderRemoveResult result = await Task.Run(() => _viewModel.RemoveGameLoader(path));
            RefreshGameIntegration();
            string kept = result.Kept.Count == 0
                ? ""
                : "\n\nKept (not written by this app):\n" + string.Join("\n", result.Kept);
            await Dialogs.Info(this, "Loader removed",
                $"{result.HostName} {(result.LoaderRemoved ? "removed" : "not present")}." + kept);
        }
        catch (Exception exception) when (exception is PackageException or IOException or UnauthorizedAccessException)
        {
            await Dialogs.Info(this, "Could not remove loader", exception.Message);
        }
    }

    private async Task ShowGameLoaderLogAsync()
    {
        string tail = _viewModel.GameLoaderLog(Settings.TargetPath.Trim(), 60);
        if (tail.Length == 0)
        {
            await Dialogs.Info(this, "VIMM loader log",
                "No run yet. Start Darner once with the loader installed, then open this again.");
            return;
        }

        await Dialogs.Info(this, "VIMM loader log", tail);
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
