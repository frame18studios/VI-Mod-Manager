using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using ViModManager.Core;
using ViModManager.Models;

namespace ViModManager.Views;

public partial class MainWindow
{
    private TextBox _gamePathBox = null!;
    private TextBlock _gameFolderInfo = null!;
    private TextBlock _gameInfo = null!;
    private Button _gameInstallButton = null!;
    private Button _gameLaunchButton = null!;
    private Button _gameModeButton = null!;
    private Button _gameRemoveButton = null!;
    private Button _gameSafeModeButton = null!;
    private Button _gameOrderButton = null!;
    private Button _gameBuildButton = null!;
    private StackPanel _gameCompatPanel = null!;
    private StackPanel _gamePluginsPanel = null!;

    private TextBox _saveFolderBox = null!;
    private ComboBox _saveProfileCombo = null!;
    private TextBlock _saveInfo = null!;
    private StackPanel _saveListPanel = null!;

    private TextBlock _sessionInfo = null!;
    private StackPanel _sessionPanel = null!;

    /// <summary>
    /// The game folder is separate from the deploy target. An empty game path falls back to the
    /// target folder so existing single-folder setups keep working.
    /// </summary>
    private string GameFolder()
    {
        string game = Settings.GamePath.Trim();
        return game.Length > 0 ? game : Settings.TargetPath.Trim();
    }

    private Control BuildGamePage() => BuildTabbed(
        Pages.Game,
        0,
        ("Integration", BuildGameIntegrationTab, RefreshGameIntegration),
        ("Saves", BuildGameSavesTab, RefreshSaves),
        ("Sessions", BuildGameSessionsTab, RefreshSessions));

    // ------------------------------------------------------------- integration
    private Control BuildGameIntegrationTab()
    {
        var root = Ui.VStack(14);

        var (folderCard, folderBody) = SectionCard("Game folder",
            "Optional. The target folder is used when this is empty.");
        _gamePathBox = Ui.Field("Path to the game folder", Settings.GamePath);
        var browse = Ui.BusyBtn("Browse", ChooseGameFolderAsync, "ghost chip");
        browse.Margin = new Thickness(8, 0, 0, 0);
        var save = Ui.Btn("Save", SaveGameFolder, "primary chip");
        save.Margin = new Thickness(8, 0, 0, 0);
        var detect = Ui.Btn("Detect", DetectGameFolder, "soft chip",
            "Check the folder for a supported game and loader host");
        detect.Margin = new Thickness(8, 0, 0, 0);
        var folderRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto,Auto") };
        folderRow.Children.Add(_gamePathBox);
        Grid.SetColumn(browse, 1);
        folderRow.Children.Add(browse);
        Grid.SetColumn(save, 2);
        folderRow.Children.Add(save);
        Grid.SetColumn(detect, 3);
        folderRow.Children.Add(detect);
        folderBody.Children.Add(folderRow);
        _gameFolderInfo = Ui.Muted("Choose a game folder, or use the target folder.", true, 11.5);
        folderBody.Children.Add(_gameFolderInfo);
        root.Children.Add(folderCard);

        var (gameCard, gameBody) = SectionCard("Loader and launch");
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
        _gameRemoveButton = Ui.BusyBtn("Remove loader", RemoveGameLoaderAsync, "ghost chip",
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
        gameBody.Children.Add(gameRow);
        gameBody.Children.Add(Ui.Muted(
            "Probe writes a log but runs nothing. Loading executes each .asi inside Darner; "
            + "close Darner before installing or removing.", true, 10.5));
        root.Children.Add(gameCard);

        var (compatCard, compatBody) = SectionCard("Build compatibility",
            "Mods that declare a game version are compared with the labelled build.");
        _gameCompatPanel = Ui.VStack(6);
        compatBody.Children.Add(_gameCompatPanel);
        root.Children.Add(compatCard);

        var (pluginsCard, pluginsBody) = SectionCard("Plugins in the game folder");
        _gamePluginsPanel = Ui.VStack(6);
        pluginsBody.Children.Add(_gamePluginsPanel);
        root.Children.Add(pluginsCard);

        return PageScroller(root);
    }

    private async Task ChooseGameFolderAsync()
    {
        if (await PickFolderAsync("Select the game folder") is { } chosen)
        {
            _gamePathBox.Text = chosen;
            DetectGameFolder();
        }
    }

    private void SaveGameFolder()
    {
        string path = _gamePathBox.Text?.Trim() ?? "";
        if (path.Length > 0 && !Directory.Exists(path))
        {
            Notify("That game folder does not exist.", "warn");
            return;
        }

        Settings.GamePath = path;
        _services.Settings.Save();
        RefreshGameIntegration();
        RefreshShellState();
        KickShellDriftScan();
        Notify(path.Length == 0 ? "Game folder cleared; using the target folder." : "Game folder saved.", "good");
    }

    private void DetectGameFolder()
    {
        string typed = _gamePathBox.Text?.Trim() ?? "";
        string path = typed.Length > 0 ? typed : GameFolder();
        GameDetection detection = _viewModel.DetectGame(path);
        _gameFolderInfo.Text = detection.Message;
    }

    private void RefreshGameIntegration()
    {
        if (_gameInfo is null || _gameInstallButton is null || _gameModeButton is null
            || _gameRemoveButton is null || _gameSafeModeButton is null || _gameOrderButton is null
            || _gameLaunchButton is null || _gameBuildButton is null)
        {
            return;
        }

        string path = GameFolder();
        if (_gamePathBox is not null && !_gamePathBox.IsFocused)
        {
            _gamePathBox.Text = Settings.GamePath;
        }

        if (_gameFolderInfo is not null)
        {
            _gameFolderInfo.Text = path.Length == 0
                ? "No game folder chosen yet."
                : Directory.Exists(path)
                    ? (Settings.GamePath.Trim().Length > 0 ? "Game folder: " : "Using the target folder: ") + path
                    : "That folder no longer exists.";
        }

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
                lines.Add($"⚠ {mismatches} mod(s) declare a different game version than this build.");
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

        RefreshGameCompatibility(path);
        RefreshGamePlugins(path);
    }

    private void RefreshGameCompatibility(string path)
    {
        if (_gameCompatPanel is null)
        {
            return;
        }

        Ui.Clear(_gameCompatPanel);
        GameBuildRecord? build = path.Length > 0 && Directory.Exists(path)
            ? _viewModel.GameBuild(path)
            : null;
        if (build is null)
        {
            _gameCompatPanel.Children.Add(Ui.Muted(
                "No game build recorded yet. Use “Label build” above to name the current executable.", true, 11));
            return;
        }

        _gameCompatPanel.Children.Add(Ui.PropertyGrid(new[]
        {
            ("Current build", build.Label.Length > 0 ? build.Label : "Unlabelled"),
            ("Fingerprint", build.HashPrefix),
        }));

        var rows = _viewModel.GameCompatibility(path);
        if (rows.Count == 0)
        {
            _gameCompatPanel.Children.Add(Ui.Muted("No mod declares a game version yet.", true, 11));
            return;
        }

        foreach (ModGameCompatibility item in rows.Take(25))
        {
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto") };
            row.Children.Add(Ui.Text(item.ModName, null, true, 12));
            var declared = Ui.Mono(item.Declared, true);
            declared.Margin = new Thickness(8, 0);
            declared.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(declared, 1);
            row.Children.Add(declared);
            Border badge = Ui.Badge(item.State, item.State switch
            {
                "match" => "good",
                "mismatch" => "danger",
                _ => "warn",
            });
            Grid.SetColumn(badge, 2);
            row.Children.Add(badge);
            _gameCompatPanel.Children.Add(row);
        }

        if (rows.Count > 25)
        {
            _gameCompatPanel.Children.Add(Ui.Muted($"+{rows.Count - 25} more mod(s).", true, 11));
        }
    }

    private void RefreshGamePlugins(string path)
    {
        if (_gamePluginsPanel is null)
        {
            return;
        }

        Ui.Clear(_gamePluginsPanel);
        IReadOnlyList<AsiPluginInfo> plugins = path.Length > 0 && Directory.Exists(path)
            ? _viewModel.GamePlugins(path)
            : Array.Empty<AsiPluginInfo>();
        if (plugins.Count == 0)
        {
            _gamePluginsPanel.Children.Add(Ui.Muted("No .asi plugins in this folder.", true, 11));
            return;
        }

        foreach (AsiPluginInfo plugin in plugins.Take(30))
        {
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto") };
            row.Children.Add(Ui.Mono(plugin.FileName, true));
            Border badge = Ui.Badge(plugin.Enabled ? "Enabled" : "Disabled", plugin.Enabled ? "good" : "warn");
            badge.Margin = new Thickness(8, 0);
            Grid.SetColumn(badge, 1);
            row.Children.Add(badge);
            var size = Ui.Muted(FormatBytes(plugin.Bytes), false, 11);
            size.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(size, 2);
            row.Children.Add(size);
            _gamePluginsPanel.Children.Add(row);
        }

        if (plugins.Count > 30)
        {
            _gamePluginsPanel.Children.Add(Ui.Muted($"+{plugins.Count - 30} more plugin(s).", true, 11));
        }
    }

    private async Task LabelGameBuildAsync()
    {
        string path = GameFolder();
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
        RefreshShellState();
    }

    private async Task LaunchGameAsync()
    {
        string path = GameFolder();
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
    {
        string path = GameFolder();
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
        string path = GameFolder();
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
        string path = GameFolder();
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

    private async Task ToggleGameLoaderModeAsync()
    {
        string path = GameFolder();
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
        string path = GameFolder();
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
        string tail = _viewModel.GameLoaderLog(GameFolder(), 60);
        if (tail.Length == 0)
        {
            await Dialogs.Info(this, "VIMM loader log",
                "No run yet. Start Darner once with the loader installed, then open this again.");
            return;
        }

        await Dialogs.Info(this, "VIMM loader log", tail);
    }

    // ------------------------------------------------------------------ saves
    private Control BuildGameSavesTab()
    {
        var root = Ui.VStack(14);

        var (folderCard, folderBody) = SectionCard("Save folder",
            "The folder the game writes saves to. Remembered on this computer.");
        _saveFolderBox = Ui.Field("Path to the save folder", Settings.SaveFolder);
        var browse = Ui.BusyBtn("Browse", ChooseSaveFolderAsync, "ghost chip");
        browse.Margin = new Thickness(8, 0, 0, 0);
        var save = Ui.Btn("Save", SaveSaveFolder, "primary chip");
        save.Margin = new Thickness(8, 0, 0, 0);
        var folderRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto") };
        folderRow.Children.Add(_saveFolderBox);
        Grid.SetColumn(browse, 1);
        folderRow.Children.Add(browse);
        Grid.SetColumn(save, 2);
        folderRow.Children.Add(save);
        folderBody.Children.Add(folderRow);
        root.Children.Add(folderCard);

        var (backupCard, backupBody) = SectionCard("Backups",
            "Per profile, stored in the local data folder.");
        backupBody.Children.Add(Ui.Muted(
            "Backing up copies the save folder into the data root. Restoring verifies every file first and "
            + "backs up the current saves before writing, so it is reversible.",
            true, 11.5));
        _saveProfileCombo = Ui.Drop(new[] { "Default" }, "Default", _ => RefreshSaves(), "Profile to back up");
        _saveProfileCombo.HorizontalAlignment = HorizontalAlignment.Left;
        _saveProfileCombo.MinWidth = 220;
        var profileRow = Ui.HStack(10);
        profileRow.Children.Add(Ui.Text("Profile", null, false, 12));
        profileRow.Children.Add(_saveProfileCombo);
        backupBody.Children.Add(profileRow);

        var backup = Ui.BusyBtn("Back up now", BackupSavesAsync, "primary chip",
            "Copy the save folder into this profile's backup list");
        backup.HorizontalAlignment = HorizontalAlignment.Left;
        backupBody.Children.Add(backup);

        _saveInfo = Ui.Muted("No save backups yet.", true, 11.5);
        backupBody.Children.Add(Ui.Inset(_saveInfo, new Thickness(14)));
        _saveListPanel = Ui.VStack(6);
        backupBody.Children.Add(_saveListPanel);
        root.Children.Add(backupCard);

        return PageScroller(root);
    }

    private async Task ChooseSaveFolderAsync()
    {
        if (await PickFolderAsync("Select the save folder") is { } chosen)
        {
            _saveFolderBox.Text = chosen;
            SaveSaveFolder();
        }
    }

    private void SaveSaveFolder()
    {
        Settings.SaveFolder = _saveFolderBox.Text?.Trim() ?? "";
        _services.Settings.Save();
        RefreshSaves();
        Notify("Save folder remembered.", "good");
    }

    private string SelectedSaveProfileId()
    {
        string name = _saveProfileCombo?.SelectedItem as string ?? "";
        ModProfile? profile = _viewModel.Profiles().FirstOrDefault(item =>
            string.Equals(item.Name, name, StringComparison.OrdinalIgnoreCase));
        if (profile is null)
        {
            return name.Length == 0 ? "default" : name;
        }

        return string.IsNullOrWhiteSpace(profile.Id) ? profile.Name : profile.Id;
    }

    private bool _refreshingSaves;

    private void RefreshSaves()
    {
        if (_saveListPanel is null || _saveInfo is null || _refreshingSaves)
        {
            return;
        }

        _refreshingSaves = true;
        try
        {

        var profiles = _viewModel.Profiles();
        var names = profiles.Count == 0
            ? new List<string> { "Default" }
            : profiles.Select(profile => profile.Name).ToList();
        string? selected = _saveProfileCombo?.SelectedItem as string;
        if (_saveProfileCombo is not null)
        {
            _saveProfileCombo.ItemsSource = names;
            _saveProfileCombo.SelectedItem = selected is not null && names.Contains(selected)
                ? selected
                : names[0];
        }

        if (_saveFolderBox is not null && !_saveFolderBox.IsFocused)
        {
            _saveFolderBox.Text = Settings.SaveFolder;
        }

        Ui.Clear(_saveListPanel);
        string profileId = SelectedSaveProfileId();
        IReadOnlyList<SaveBackupInfo> backups = _services.Manager.SaveGames.List(profileId);
        _saveInfo.Text = backups.Count == 0
            ? "No save backups for this profile yet."
            : $"{backups.Count} backup(s) · {FormatBytes(backups.Sum(backup => backup.Bytes))}";

        foreach (SaveBackupInfo backup in backups.Take(25))
        {
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
            var text = Ui.VStack(2);
            text.Children.Add(Ui.Text(
                $"{(backup.Label.Length > 0 ? backup.Label : "Backup")} · {backup.Time}",
                null, false, 12.5, Avalonia.Media.FontWeight.SemiBold));
            text.Children.Add(Ui.Muted(
                $"{backup.Files} file(s) · {FormatBytes(backup.Bytes)} · from {backup.SourcePath}",
                true, 10.5));
            row.Children.Add(text);

            SaveBackupInfo captured = backup;
            var restore = Ui.BusyBtn("Restore", () => RestoreSavesAsync(captured), "soft chip",
                "Restore this backup into the save folder");
            restore.Margin = new Thickness(10, 0, 0, 0);
            restore.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(restore, 1);
            row.Children.Add(restore);

            _saveListPanel.Children.Add(Ui.Panel(row, "tight"));
        }

        if (backups.Count > 25)
        {
            _saveListPanel.Children.Add(Ui.Muted($"+{backups.Count - 25} older backup(s) not shown.", true, 11));
        }
        }
        finally
        {
            _refreshingSaves = false;
        }
    }

    private async Task BackupSavesAsync()
    {
        string folder = _saveFolderBox?.Text?.Trim() ?? "";
        if (folder.Length == 0 || !Directory.Exists(folder))
        {
            await Dialogs.Info(this, "Save backup", "Choose an existing save folder first.");
            return;
        }

        string profileId = SelectedSaveProfileId();
        string? label = await Dialogs.Prompt(this, "Back up saves", "Optional label for this backup:", "");
        if (label is null)
        {
            return;
        }

        BeginBusy("Backing up saves…");
        try
        {
            SaveBackupInfo info = await Task.Run(() =>
                _services.Manager.SaveGames.Backup(profileId, folder, label));
            RefreshSaves();
            Notify($"Backed up {info.Files} save file(s).", "good");
            await Dialogs.Info(this, "Save backup created",
                $"{info.Files} file(s) · {FormatBytes(info.Bytes)}\nSaved in:\n{info.Folder}");
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or InvalidOperationException
                or DirectoryNotFoundException)
        {
            await Dialogs.Info(this, "Could not back up saves", exception.Message);
        }
        finally
        {
            EndBusy();
        }
    }

    private async Task RestoreSavesAsync(SaveBackupInfo backup)
    {
        string folder = _saveFolderBox?.Text?.Trim() ?? "";
        if (folder.Length == 0)
        {
            await Dialogs.Info(this, "Restore saves", "Choose the save folder to restore into first.");
            return;
        }

        bool confirmed = await Dialogs.Confirm(this, "Restore saves",
            $"Restore “{(backup.Label.Length > 0 ? backup.Label : backup.Time)}” into\n{folder}?\n\n"
            + "Every restored file is verified against the backup manifest, and the current save folder "
            + "is backed up first so this can be undone.",
            "Restore", true);
        if (!confirmed)
        {
            return;
        }

        BeginBusy("Restoring saves…");
        try
        {
            SaveBackupInfo info = await Task.Run(() =>
                _services.Manager.SaveGames.Restore(backup.ProfileId, backup.Id, folder));
            RefreshSaves();
            Notify("Saves restored.", "good");
            await Dialogs.Info(this, "Saves restored",
                $"{info.Files} file(s) restored to\n{info.SourcePath}");
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or InvalidOperationException
                or InvalidDataException or FileNotFoundException)
        {
            await Dialogs.Info(this, "Could not restore saves", exception.Message);
        }
        finally
        {
            EndBusy();
        }
    }

    // --------------------------------------------------------------- sessions
    private Control BuildGameSessionsTab()
    {
        var root = Ui.VStack(14);
        var (card, body) = SectionCard("Loader sessions", "Newest first; the local store keeps the latest 100.");
        _sessionInfo = Ui.Muted("", true, 11.5);
        body.Children.Add(_sessionInfo);
        _sessionPanel = Ui.VStack(6);
        body.Children.Add(_sessionPanel);
        body.Children.Add(Ui.Btn("Refresh", RefreshSessions, "ghost chip"));
        root.Children.Add(card);
        return PageScroller(root);
    }

    private void RefreshSessions()
    {
        if (_sessionPanel is null || _sessionInfo is null)
        {
            return;
        }

        Ui.Clear(_sessionPanel);
        string path = GameFolder();
        if (path.Length == 0 || !Directory.Exists(path))
        {
            _sessionInfo.Text = "Choose a game folder first.";
            return;
        }

        IReadOnlyList<GameSessionRecord> sessions = _viewModel.GameSessions(path);
        bool changed = _viewModel.GameChangedSinceLastSession(path);
        _sessionInfo.Text = (sessions.Count == 0
            ? "No loader changes recorded for this folder yet."
            : $"{sessions.Count} recorded change(s) for this folder.")
            + (changed ? "\n⚠ The game executable changed since the last session (possible update)." : "");

        foreach (GameSessionRecord record in sessions.Take(50))
        {
            var row = Ui.VStack(2);
            var title = Ui.HStack(8);
            title.Children.Add(Ui.Text(record.At, null, false, 12, Avalonia.Media.FontWeight.SemiBold));
            title.Children.Add(Ui.Badge(record.Mode, "accent"));
            row.Children.Add(title);
            if (record.Detail.Length > 0)
            {
                row.Children.Add(Ui.Muted(record.Detail, true, 11));
            }

            if (record.GameExecutable.Length > 0)
            {
                row.Children.Add(Ui.Mono(record.GameExecutable, true));
            }

            _sessionPanel.Children.Add(Ui.Panel(row, "tight"));
        }

        if (sessions.Count > 50)
        {
            _sessionPanel.Children.Add(Ui.Muted($"+{sessions.Count - 50} older session(s).", true, 11));
        }
    }
}
