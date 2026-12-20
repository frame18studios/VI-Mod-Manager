using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using ViModManager.Core;
using ViModManager.Models;

namespace ViModManager.Views;

public partial class MainWindow
{
    private TextBox _gamePathBox = null!;
    private TextBox _gameLauncherBox = null!;
    private ComboBox _gameSavedCombo = null!;
    private bool _suppressGameCombo;
    private TextBlock _gameFolderInfo = null!;
    private ContentControl _gamePreflightHost = null!;
    private ContentControl _gameCrashHost = null!;
    private TextBlock _gameInfo = null!;
    private Button _gameInstallButton = null!;
    private Button _gameLaunchButton = null!;
    private Button _gameModeButton = null!;
    private Button _gameRemoveButton = null!;
    private Button _gameSafeModeButton = null!;
    private Button _gameOrderButton = null!;
    private Button _gameBuildButton = null!;
    private NumericUpDown _gameDelayBox = null!;
    private StackPanel _gameCompatPanel = null!;
    private StackPanel _gamePluginsPanel = null!;
    private StackPanel _gameReadinessPanel = null!;
    private TextBox _gamePluginFilter = null!;
    private ContentControl _gameFolderMismatch = null!;
    private IReadOnlyList<AsiPluginInfo> _gamePlugins = Array.Empty<AsiPluginInfo>();
    private AsiLogSummary _gameLastLog = new(0, 0, "", Array.Empty<string>());
    private TextBox _gameLogTail = null!;

    private TextBox _saveFolderBox = null!;
    private ComboBox _saveProfileCombo = null!;
    private TextBlock _saveInfo = null!;
    private StackPanel _saveListPanel = null!;

    private TextBlock _sessionInfo = null!;
    private StackPanel _sessionPanel = null!;

    private TextBlock _liveStatus = null!;
    private ComboBox _liveLogCombo = null!;
    private TextBox _liveLog = null!;
    private StackPanel _livePlugins = null!;
    private DispatcherTimer? _liveTimer;
    private Dictionary<string, (long Bytes, DateTime LastWrite)> _liveBaseline = new(StringComparer.OrdinalIgnoreCase);
    private int _liveScan;
    private bool _liveRefreshing;
    private bool _liveLogUpdating;

    private sealed record LivePlugin(string RelativePath, bool Enabled, long Bytes, DateTime LastWrite);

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
        ("Sessions", BuildGameSessionsTab, RefreshSessions),
        ("Live", BuildGameLiveTab, RefreshGameLive));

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
        var folderRow = Ui.VStack(8);
        folderRow.Children.Add(_gamePathBox);
        var folderButtons = new WrapPanel();
        folderButtons.Children.Add(Spaced(browse));
        folderButtons.Children.Add(Spaced(save));
        folderButtons.Children.Add(Spaced(detect));
        folderRow.Children.Add(folderButtons);
        folderBody.Children.Add(folderRow);

        var launcherBlock = Ui.VStack(6);
        launcherBlock.Margin = new Thickness(0, 8, 0, 0);
        _gameLauncherBox = Ui.Field("Optional: launcher executable outside the game folder",
            Settings.LauncherPath);
        launcherBlock.Children.Add(_gameLauncherBox);
        var launcherButtons = new WrapPanel();
        launcherButtons.Children.Add(Spaced(Ui.BusyBtn("Pick launcher…", ChooseLauncherAsync, "ghost chip",
            "Choose the launcher EXE you start the game with")));
        launcherBlock.Children.Add(launcherButtons);
        folderBody.Children.Add(launcherBlock);

        var savedRow = Ui.HStack(8);
        savedRow.Margin = new Thickness(0, 8, 0, 0);
        _gameSavedCombo = new ComboBox
        {
            PlaceholderText = "Saved game folders",
            MinWidth = 320,
            HorizontalAlignment = HorizontalAlignment.Left,
        };
        AutomationProperties.SetName(_gameSavedCombo, "Saved game folders");
        AutomationProperties.SetHelpText(_gameSavedCombo,
            "Pick a folder you used before. It fills the path field; press Save to make it current.");
        _gameSavedCombo.SelectionChanged += (_, _) =>
        {
            if (_suppressGameCombo || _gameSavedCombo.SelectedItem is not string saved)
            {
                return;
            }

            _gamePathBox.Text = saved;
            DetectGameFolder();
        };
        savedRow.Children.Add(_gameSavedCombo);
        savedRow.Children.Add(Ui.Btn("Remove", () =>
        {
            Settings.ForgetGameFolder(_gamePathBox.Text?.Trim() ?? "");
            _services.Settings.Save();
            RefreshGameIntegration();
        }, "ghost chip", "Remove this path from the saved list only"));
        folderBody.Children.Add(savedRow);

        _gameFolderInfo = Ui.Muted("Choose a game folder, or use the target folder.", true, 11.5);
        folderBody.Children.Add(_gameFolderInfo);
        var folderLinks = new WrapPanel();
        folderLinks.Children.Add(Spaced(Ui.BusyBtn("Use running game", UseRunningGameFolderAsync, "soft chip",
            "Fill the path from a running game or launcher process")));
        folderLinks.Children.Add(Spaced(Ui.Btn("Open game folder", () =>
        {
            string folder = GameFolder();
            if (folder.Length > 0 && Directory.Exists(folder))
            {
                OpenFolderInExplorer(folder);
            }
        }, "ghost chip")));
        folderLinks.Children.Add(Spaced(Ui.Btn("Open loader folder", () =>
        {
            string folder = GameFolder();
            if (folder.Length == 0)
            {
                return;
            }

            string loader = Path.Combine(folder, GameIntegration.LogFolderName);
            if (Directory.Exists(loader))
            {
                OpenFolderInExplorer(loader);
            }
            else
            {
                Notify("The loader folder does not exist yet: install the loader first.", "info");
            }
        }, "ghost chip", "Config and log written by the VIMM loader")));
        folderBody.Children.Add(folderLinks);
        root.Children.Add(folderCard);

        _gameFolderMismatch = new ContentControl();
        root.Children.Add(_gameFolderMismatch);

        var (gameCard, gameBody) = SectionCard("Loader and launch");
        gameBody.Children.Add(Ui.Muted(
            "The game loads its proxy DLL from the game folder. VIMM installs its loader under a DLL name the game imports (winmm.dll is the common host) "
            + "and keeps its config and log in the VIMM folder. "
            + "Game data and .asi files are never changed here.",
            true, 11.5));
        _gameReadinessPanel = Ui.VStack(4);
        gameBody.Children.Add(Ui.Inset(_gameReadinessPanel, new Thickness(12)));
        _gamePreflightHost = new ContentControl();
        gameBody.Children.Add(_gamePreflightHost);
        _gameCrashHost = new ContentControl();
        gameBody.Children.Add(_gameCrashHost);
        _gameInfo = Ui.Muted("Choose a game folder to detect the compatibility layer.", true, 11.5);
        gameBody.Children.Add(_gameInfo);
        var gameRow = new WrapPanel();
        _gameLaunchButton = Ui.BusyBtn("Launch game", LaunchGameAsync, "primary chip",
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
        var delayRow = Ui.HStack(8);
        delayRow.Margin = new Thickness(0, 6, 0, 0);
        delayRow.Children.Add(Ui.Muted("Loader delay", false, 11.5));
        _gameDelayBox = new NumericUpDown
        {
            Minimum = 0,
            Maximum = 10000,
            Increment = 50,
            FormatString = "0",
            Width = 110,
        };
        AutomationProperties.SetName(_gameDelayBox, "Loader delay in milliseconds");
        AutomationProperties.SetHelpText(_gameDelayBox,
            "How long the loader waits before loading .asi files.");
        delayRow.Children.Add(_gameDelayBox);
        delayRow.Children.Add(Ui.BusyBtn("Apply delay", ApplyLoaderDelayAsync, "ghost chip",
            "Save the delay into the loader config"));
        gameBody.Children.Add(delayRow);
        gameBody.Children.Add(Ui.Muted(
            "Probe writes a log but runs nothing. Loading executes each .asi inside the game; "
            + "close the game before installing or removing.", true, 10.5));
        root.Children.Add(gameCard);

        var (compatCard, compatBody) = SectionCard("Build compatibility",
            "Mods that declare a game version are compared with the labelled build.");
        _gameCompatPanel = Ui.VStack(6);
        compatBody.Children.Add(_gameCompatPanel);
        root.Children.Add(compatCard);

        var (pluginsCard, pluginsBody) = SectionCard("Plugins in the game folder");
        _gamePluginFilter = Ui.Search("Filter plugins…", _ => RenderGamePlugins(_gamePlugins, _gameLastLog));
        _gamePluginFilter.Margin = new Thickness(0, 0, 0, 8);
        pluginsBody.Children.Add(_gamePluginFilter);
        var pluginActions = new WrapPanel();
        pluginActions.Margin = new Thickness(0, 0, 0, 8);
        pluginActions.Children.Add(Ui.BusyBtn("Pin order from mods", AlignPluginOrderAsync, "ghost chip",
            "Use the mod load order to pin the plugin load order (same folder only)"));
        pluginsBody.Children.Add(pluginActions);
        _gamePluginsPanel = Ui.VStack(6);
        pluginsBody.Children.Add(_gamePluginsPanel);
        root.Children.Add(pluginsCard);

        var (logCard, logBody) = SectionCard("Loader log", "Bounded tail of the last run");
        _gameLogTail = Ui.Readout("No run recorded yet.", 170);
        logBody.Children.Add(_gameLogTail);
        var logActions = new WrapPanel();
        logActions.Children.Add(Spaced(Ui.Btn("Refresh", RefreshGameIntegration, "ghost chip")));
        logActions.Children.Add(Spaced(Ui.Btn("Copy", CopyGameLog, "ghost chip",
            "Copy the tail to the clipboard")));
        logActions.Children.Add(Spaced(Ui.Btn("Open log file", () =>
        {
            string log = Path.Combine(GameFolder(), GameIntegration.LogFolderName, GameIntegration.LogFileName);
            if (File.Exists(log))
            {
                RevealInExplorer(log);
            }
            else
            {
                Notify("No loader log yet. Start the game once with the loader installed.", "info");
            }
        }, "ghost chip")));
        logBody.Children.Add(logActions);
        root.Children.Add(logCard);

        return PageScroller(root);
    }

    private void CopyGameLog()
    {
        if (TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard && _gameLogTail is not null)
        {
            _ = clipboard.SetTextAsync(_gameLogTail.Text ?? "");
        }
    }

    private async Task ChooseGameFolderAsync()
    {
        if (await PickFolderAsync("Select the game folder") is { } chosen)
        {
            _gamePathBox.Text = chosen;
            DetectGameFolder();
        }
    }

    private async Task ChooseLauncherAsync()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Choose the launcher executable",
            AllowMultiple = false,
            FileTypeFilter = new[]
            {
                new FilePickerFileType("Windows executables") { Patterns = new[] { "*.exe" } },
            },
        });
        string? path = files.Count == 0 ? null : files[0].TryGetLocalPath();
        if (path is not null)
        {
            _gameLauncherBox.Text = path;
        }
    }

    private async Task UseRunningGameFolderAsync()
    {
        string? executable = await Task.Run(() => _viewModel.RunningGameExecutable());
        if (executable is null)
        {
            Notify("No running game or launcher was found.", "info");
            return;
        }

        string? folder = Path.GetDirectoryName(executable);
        if (folder is not null)
        {
            _gamePathBox.Text = folder;
        }

        _gameLauncherBox.Text = executable;
        _gameFolderInfo.Text = "Detected from a running process: " + executable;
    }

    private void SaveGameFolder()
    {
        string path = _gamePathBox.Text?.Trim() ?? "";
        if (path.Length > 0 && !Directory.Exists(path))
        {
            Notify("That game folder does not exist.", "warn");
            return;
        }

        string launcher = _gameLauncherBox.Text?.Trim() ?? "";
        if (launcher.Length > 0
            && (!File.Exists(launcher)
                || !string.Equals(Path.GetExtension(launcher), ".exe", StringComparison.OrdinalIgnoreCase)))
        {
            Notify("The launcher must be an existing .exe file.", "warn");
            return;
        }

        Settings.GamePath = path;
        Settings.LauncherPath = launcher;
        if (path.Length > 0)
        {
            Settings.RememberGameFolder(path);
        }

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

    private sealed record GameIntegrationSnapshot(
        GamePreflightReport Preflight,
        bool Running,
        GameBuildRecord? Build,
        IReadOnlyList<ModGameCompatibility> Compatibility,
        GameSessionRecord? LatestSession,
        string LogTail);

    private int _gameScan;

    private void RefreshGameIntegration() =>
        Ui.RunGuarded(this, "Game integration", RefreshGameIntegrationAsync);

    /// <summary>
    /// Reads loader, plugin, build and session state off the UI thread, then renders the result.
    /// A newer refresh wins; an older scan can never overwrite fresher controls.
    /// </summary>
    private async Task RefreshGameIntegrationAsync()
    {
        if (_gameInfo is null || _gameInstallButton is null || _gameModeButton is null
            || _gameRemoveButton is null || _gameSafeModeButton is null || _gameOrderButton is null
            || _gameLaunchButton is null || _gameBuildButton is null)
        {
            return;
        }

        int scan = ++_gameScan;
        string path = GameFolder();
        if (_gamePathBox is not null && !_gamePathBox.IsFocused)
        {
            _gamePathBox.Text = Settings.GamePath;
        }

        if (_gameLauncherBox is not null && !_gameLauncherBox.IsFocused)
        {
            _gameLauncherBox.Text = Settings.LauncherPath;
        }

        if (_gameSavedCombo is not null)
        {
            _suppressGameCombo = true;
            try
            {
                _gameSavedCombo.ItemsSource = Settings.SavedGameFolders.ToList();
                string current = Settings.GamePath.Trim();
                _gameSavedCombo.SelectedItem = Settings.SavedGameFolders.FirstOrDefault(saved =>
                    string.Equals(saved, current, StringComparison.OrdinalIgnoreCase));
            }
            finally
            {
                _suppressGameCombo = false;
            }
        }

        if (_gameFolderInfo is not null)
        {
            _gameFolderInfo.Text = path.Length == 0
                ? "No game folder chosen yet."
                : Directory.Exists(path)
                    ? (Settings.GamePath.Trim().Length > 0 ? "Game folder: " : "Using the target folder: ") + path
                    : "That folder no longer exists.";
        }

        bool folderExists = path.Length > 0 && Directory.Exists(path);
        GameIntegrationSnapshot snapshot;
        try
        {
            snapshot = await Task.Run(() =>
            {
                GamePreflightReport preflight = _viewModel.GamePreflight(path);
                AsiLoaderStatus status = preflight.Status;
                bool running = status.GameDetected
                    && _viewModel.GameRunning(path, Settings.LauncherPath);
                GameBuildRecord? build = status.GameDetected ? _viewModel.GameBuild(path) : null;
                IReadOnlyList<ModGameCompatibility> compatibility = status.GameDetected
                    ? _viewModel.GameCompatibility(path)
                    : Array.Empty<ModGameCompatibility>();
                GameSessionRecord? latest = folderExists
                    ? _viewModel.GameSessions(path).FirstOrDefault()
                    : null;
                string logTail = status.GameDetected ? _viewModel.GameLoaderLog(path, 80) : "";
                return new GameIntegrationSnapshot(preflight, running, build, compatibility, latest, logTail);
            });
        }
        catch (Exception exception)
        {
            if (scan == _gameScan && _gameInfo is not null)
            {
                _gameInfo.Text = "Could not read game state: " + exception.Message;
            }

            return;
        }

        if (scan != _gameScan || _gameInfo is null)
        {
            return;
        }

        AsiLoaderStatus currentStatus = snapshot.Preflight.Status;
        AsiConfig currentConfig = snapshot.Preflight.Config;
        var lines = new List<string> { currentStatus.Message };
        if (currentStatus.GameDetected)
        {
            if (snapshot.Running)
            {
                lines.Add("The game is running; loader files are locked until it closes.");
            }

            lines.Add(
                $"{snapshot.Preflight.Plugins.Count} plugin(s) · {snapshot.Preflight.Plugins.Count(p => p.Enabled)} enabled · "
                + $"{(currentConfig.SafeMode ? "safe mode" : currentConfig.ProbeMode ? "probe" : "loading")}");
            if (snapshot.Preflight.Log.Loaded > 0 || snapshot.Preflight.Log.Failed > 0)
            {
                lines.Add($"Last log: {snapshot.Preflight.Log.Loaded} loaded, {snapshot.Preflight.Log.Failed} failed"
                    + (snapshot.Preflight.Log.LastFinished.Length == 0
                        ? ""
                        : $" · {snapshot.Preflight.Log.LastFinished}"));
            }

            if (snapshot.Build is not null)
            {
                lines.Add("Game build: "
                    + (snapshot.Build.Label.Length > 0 ? snapshot.Build.Label : snapshot.Build.HashPrefix));
            }

            int mismatches = snapshot.Compatibility.Count(item => item.State == "mismatch");
            if (mismatches > 0)
            {
                lines.Add($"⚠ {mismatches} mod(s) declare a different game version than this build.");
            }

            if (snapshot.Preflight.GameChangedSinceLastSession)
            {
                lines.Add("⚠ The game executable changed since the last recorded session (possible update).");
            }
        }

        if (snapshot.LatestSession is not null)
        {
            lines.Add($"Last change {snapshot.LatestSession.At}: {snapshot.LatestSession.Mode}");
        }

        _gameInfo.Text = string.Join("\n", lines);
        _gamePreflightHost.Content = Ui.Banner(
            snapshot.Preflight.Ready ? "good" : currentStatus.GameDetected ? "warn" : "info",
            snapshot.Preflight.Ready
                ? "Ready"
                : currentStatus.GameDetected ? "Loader changes are blocked" : "Game folder not detected",
            snapshot.Preflight.Message);
        _gameLogTail.Text = snapshot.LogTail.Length == 0
            ? "No run recorded yet. Start the game once with the loader installed."
            : snapshot.LogTail;

        bool installed = currentStatus.LoaderPresent && currentStatus.LoaderMatches;
        _gameLaunchButton.IsEnabled = currentStatus.GameDetected && !snapshot.Running;
        _gameInstallButton.IsEnabled = currentStatus.GameDetected && !installed;
        _gameModeButton.IsEnabled = installed;
        _gameModeButton.Content = currentStatus.ProbeMode ? "Probe only" : "Loading on";
        _gameRemoveButton.IsEnabled = currentStatus.LoaderPresent || currentStatus.ConfigPresent;
        _gameSafeModeButton.IsEnabled = installed;
        _gameSafeModeButton.Content = currentConfig.SafeMode ? "Safe mode: on" : "Safe mode: off";
        _gameOrderButton.IsEnabled = currentStatus.GameDetected;
        _gameBuildButton.IsEnabled = currentStatus.GameDetected;
        if (_gameDelayBox is not null && !_gameDelayBox.IsFocused)
        {
            _gameDelayBox.Value = currentConfig.DelayMs;
            _gameDelayBox.IsEnabled = installed;
        }

        RenderGameCrashAssist(snapshot, installed, currentConfig);

        RenderGameCompatibility(snapshot.Build, snapshot.Compatibility);
        RenderGamePlugins(snapshot.Preflight.Plugins, snapshot.Preflight.Log);
        RenderGameReadiness(snapshot, path);
        UpdateGameFolderMismatch(path);
    }

    private void RenderGameReadiness(GameIntegrationSnapshot snapshot, string gamePath)
    {
        if (_gameReadinessPanel is null)
        {
            return;
        }

        Ui.Clear(_gameReadinessPanel);
        AsiLoaderStatus status = snapshot.Preflight.Status;
        AsiConfig config = snapshot.Preflight.Config;
        string target = Settings.TargetPath.Trim();
        bool aligned = gamePath.Length > 0 && target.Length > 0
            && (IsSameFolder(gamePath, target) || IsInside(gamePath, target));
        bool loaderOk = status.LoaderPresent && status.LoaderMatches;
        string save = Settings.SaveFolder.Trim();
        bool saveOk = save.Length > 0 && Directory.Exists(save);
        bool buildOk = snapshot.Build is not null && snapshot.Build.Label.Length > 0;

        AddReadinessRow("Game folder", status.GameDetected,
            status.GameDetected ? status.Folder : "Not detected - set it above.",
            warningWhenOff: true);
        string launcherPath = Settings.LauncherPath.Trim();
        AddReadinessRow("Launcher", launcherPath.Length == 0 || File.Exists(launcherPath),
            launcherPath.Length == 0
                ? "Using an executable from the game folder."
                : launcherPath,
            warningWhenOff: true);
        AddReadinessRow("Deploy target reaches the game", aligned,
            aligned ? target : "Deployed files may not reach the game.",
            warningWhenOff: true);
        AddReadinessRow("Loader installed", loaderOk,
            loaderOk ? status.HostName : "Not installed or a different build.",
            warningWhenOff: false);
        AddReadinessRow("Loader mode",
            !config.SafeMode && !config.ProbeMode,
            config.SafeMode ? "Safe mode: nothing loads." : config.ProbeMode ? "Probe only: nothing loads." : "Loading .asi files.",
            warningWhenOff: true);
        AddReadinessRow("Plugins", snapshot.Preflight.Plugins.Count > 0,
            $"{snapshot.Preflight.Plugins.Count(item => item.Enabled)} of {snapshot.Preflight.Plugins.Count} enabled"
            + (snapshot.Preflight.Plugins.Any(item => item.Folder.Length > 0)
                ? $" · {snapshot.Preflight.Plugins.Count(item => item.Folder.Length > 0)} in mods/plugins folders"
                : ""),
            warningWhenOff: false);
        AddReadinessRow("Last loader run", snapshot.Preflight.Log.Failed == 0,
            snapshot.Preflight.Log.Failed == 0
                ? (snapshot.Preflight.Log.Loaded > 0 ? $"{snapshot.Preflight.Log.Loaded} loaded." : "No run recorded yet.")
                : $"{snapshot.Preflight.Log.Failed} plugin(s) failed.",
            warningWhenOff: true);
        AddReadinessRow("Save folder", saveOk,
            saveOk ? save : "Not set - use the Saves tab.",
            warningWhenOff: false);
        AddReadinessRow("Game build labelled", buildOk,
            buildOk ? snapshot.Build!.Label : "Label it below for compatibility checks.",
            warningWhenOff: false);
    }

    private void AddReadinessRow(string label, bool ok, string detail, bool warningWhenOff)
    {
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
        var icon = Icons.Tinted(ok ? Icons.Check : warningWhenOff ? Icons.Warning : Icons.Info, 13,
            ok ? "GoodBrush" : warningWhenOff ? "WarnBrush" : "MutedBrush");
        icon.VerticalAlignment = VerticalAlignment.Center;
        row.Children.Add(icon);
        var text = Ui.Muted(label + (detail.Length > 0 ? " · " + detail : ""), true, 11);
        text.Margin = new Thickness(8, 0, 0, 0);
        text.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(text, 1);
        row.Children.Add(text);
        _gameReadinessPanel.Children.Add(row);
    }

    private void UpdateGameFolderMismatch(string gamePath)
    {
        if (_gameFolderMismatch is null)
        {
            return;
        }

        string target = Settings.TargetPath.Trim();
        if (gamePath.Length == 0 || target.Length == 0
            || IsSameFolder(gamePath, target))
        {
            _gameFolderMismatch.Content = null;
            return;
        }

        if (IsInside(gamePath, target))
        {
            _gameFolderMismatch.Content = Ui.Banner(
                "info",
                "Deploy target is inside the game folder",
                $"Deployed files go to {target}, a subfolder of the game folder. That is the normal "
                + "layout when the game loads mods from a mods folder.");
            return;
        }

        var useTarget = Ui.Btn("Use target for game", () =>
        {
            _gamePathBox.Text = target;
            SaveGameFolder();
        }, "soft chip", "Set the game folder to the deploy target");

        var useGame = Ui.Btn("Use game for target", () =>
        {
            Settings.TargetPath = gamePath;
            Settings.RememberTarget(gamePath);
            _services.Settings.Save();
            _guardPath = null;
            RefreshTarget();
            RefreshShellState();
            RefreshGameIntegration();
            Notify("Deploy target set to the game folder.", "good");
        }, "ghost chip", "Deploy mods into the game folder");

        var alignActions = Ui.HStack(6);
        alignActions.Children.Add(useTarget);
        alignActions.Children.Add(useGame);
        _gameFolderMismatch.Content = Ui.Banner(
            "warn",
            "Game folder differs from the deploy target",
            "Deployed mod files go to the target folder. The game only sees them when that folder is "
            + "where the game loads mods from, or after you copy them across.",
            alignActions);
    }

    private static bool IsSameFolder(string first, string second) =>
        string.Equals(Path.TrimEndingDirectorySeparator(first),
            Path.TrimEndingDirectorySeparator(second), StringComparison.OrdinalIgnoreCase);

    private static bool IsInside(string root, string candidate)
    {
        string normalizedRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        string normalizedCandidate = Path.TrimEndingDirectorySeparator(Path.GetFullPath(candidate));
        return normalizedCandidate.StartsWith(
            normalizedRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    private void RenderGameCrashAssist(
        GameIntegrationSnapshot snapshot,
        bool installed,
        AsiConfig config)
    {
        if (_gameCrashHost is null)
        {
            return;
        }

        AsiLogSummary log = snapshot.Preflight.Log;
        if (log.Failed > 0)
        {
            var failed = FailedPluginNames(snapshot.Preflight.Plugins, log);
            var failedEnabled = snapshot.Preflight.Plugins
                .Where(plugin => plugin.Enabled && failed.Contains(plugin.FileName))
                .ToList();

            var actions = Ui.HStack(6);
            if (failedEnabled.Count > 0)
            {
                actions.Children.Add(Ui.Btn("Disable failed", () => Ui.RunGuarded(this,
                    "Disable failed plugins", () => DisableFailedPluginsAsync(failedEnabled)),
                    "danger chip"));
            }

            if (installed && !config.SafeMode)
            {
                actions.Children.Add(Ui.Btn("Enable safe mode", () => Ui.RunGuarded(this,
                    "Safe mode", ToggleGameSafeModeAsync), "soft chip"));
            }

            _gameCrashHost.Content = Ui.Banner("warn", "Last run had plugin failures",
                $"{log.Failed} plugin(s) failed. Disable them, or start once in safe mode to isolate the cause.",
                actions.Children.Count == 0 ? null : actions);
        }
        else if (snapshot.Preflight.GameChangedSinceLastSession)
        {
            _gameCrashHost.Content = Ui.Banner("info", "The game executable changed",
                "A game update can break plugins. Check the build label and compatibility list below.");
        }
        else
        {
            _gameCrashHost.Content = null;
        }
    }

    private static HashSet<string> FailedPluginNames(
        IReadOnlyList<AsiPluginInfo> plugins,
        AsiLogSummary log)
    {
        var failed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string failure in log.Failures)
        {
            foreach (AsiPluginInfo plugin in plugins)
            {
                if (failure.Contains(plugin.FileName, StringComparison.OrdinalIgnoreCase))
                {
                    failed.Add(plugin.FileName);
                }
            }
        }

        return failed;
    }

    private void RenderGameCompatibility(
        GameBuildRecord? build,
        IReadOnlyList<ModGameCompatibility> rows)
    {
        if (_gameCompatPanel is null)
        {
            return;
        }

        Ui.Clear(_gameCompatPanel);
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

    private void RenderGamePlugins(IReadOnlyList<AsiPluginInfo> plugins, AsiLogSummary log)
    {
        if (_gamePluginsPanel is null)
        {
            return;
        }

        _gamePlugins = plugins;
        _gameLastLog = log;
        Ui.Clear(_gamePluginsPanel);

        string query = _gamePluginFilter?.Text?.Trim() ?? "";
        var filtered = plugins
            .Where(plugin => query.Length == 0
                || plugin.FileName.Contains(query, StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (plugins.Count == 0)
        {
            _gamePluginsPanel.Children.Add(Ui.Muted("No .asi plugins in this folder.", true, 11));
            return;
        }

        if (filtered.Count == 0)
        {
            _gamePluginsPanel.Children.Add(Ui.Muted("No plugin matches that filter.", true, 11));
            return;
        }

        var failed = FailedPluginNames(plugins, log);

        foreach (AsiPluginInfo plugin in filtered.Take(50))
        {
            var info = Ui.VStack(2);
            var title = Ui.HStack(6);
            title.Children.Add(Ui.Text(plugin.RelativePath, null, true, 12.5, FontWeight.SemiBold));
            title.Children.Add(Ui.Badge("Native", "accent"));
            title.Children.Add(Ui.Badge(plugin.Enabled ? "Enabled" : "Disabled",
                plugin.Enabled ? "good" : "warn"));
            if (failed.Contains(plugin.FileName))
            {
                title.Children.Add(Ui.Badge("Failed last run", "danger"));
            }

            info.Children.Add(title);

            var meta = new List<string> { FormatBytes(plugin.Bytes) };
            if (plugin.FileVersion.Length > 0)
            {
                meta.Add("v" + plugin.FileVersion);
            }

            if (plugin.Sha256.Length > 0)
            {
                meta.Add("sha256 " + plugin.Sha256[..12] + "…");
            }

            if (plugin.LastWrite != default)
            {
                meta.Add(plugin.LastWrite.ToString("yyyy-MM-dd"));
            }

            string provider = PluginProvider(plugin);
            meta.Add(provider.Length > 0 ? "From: " + provider : "No deployed mod provides it");
            info.Children.Add(Ui.Muted(string.Join(" · ", meta), true, 10.5));
            if (plugin.Description.Length > 0)
            {
                info.Children.Add(Ui.Muted(plugin.Description, true, 10.5));
            }

            if (plugin.ManifestSummary.Length > 0)
            {
                info.Children.Add(Ui.Muted("Manifest · " + plugin.ManifestSummary, true, 10));
            }

            AsiPluginInfo captured = plugin;
            var actions = Ui.HStack(4);
            actions.VerticalAlignment = VerticalAlignment.Center;
            actions.Children.Add(Ui.Btn(plugin.Enabled ? "Disable" : "Enable",
                () => Ui.RunGuarded(this, "Plugin state",
                    () => SetPluginEnabledAsync(captured, !captured.Enabled)),
                plugin.Enabled ? "soft chip" : "ghost chip",
                plugin.Enabled ? "Rename to .asi.disabled" : "Rename back to .asi"));
            actions.Children.Add(Ui.IconBtn("↑", () => Ui.RunGuarded(this, "Plugin order",
                () => MovePluginAsync(captured, -1)), "Move earlier in the load order"));
            actions.Children.Add(Ui.IconBtn("↓", () => Ui.RunGuarded(this, "Plugin order",
                () => MovePluginAsync(captured, 1)), "Move later in the load order"));

            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
            row.Children.Add(info);
            Grid.SetColumn(actions, 1);
            row.Children.Add(actions);
            _gamePluginsPanel.Children.Add(Ui.Inset(row, new Thickness(11, 8)));
        }

        if (filtered.Count > 50)
        {
            _gamePluginsPanel.Children.Add(Ui.Muted($"+{filtered.Count - 50} more plugin(s).", true, 11));
        }

        var failedEnabled = plugins
            .Where(plugin => plugin.Enabled && failed.Contains(plugin.FileName))
            .ToList();
        if (failedEnabled.Count > 0)
        {
            var bulk = Ui.Btn($"Disable {failedEnabled.Count} failed plugin(s)",
                () => Ui.RunGuarded(this, "Disable failed plugins",
                    () => DisableFailedPluginsAsync(failedEnabled)),
                "danger chip",
                "Rename each failed plugin to .asi.disabled after confirmation");
            bulk.HorizontalAlignment = HorizontalAlignment.Left;
            bulk.Margin = new Thickness(0, 6, 0, 0);
            _gamePluginsPanel.Children.Add(bulk);
        }
    }

    private async Task DisableFailedPluginsAsync(IReadOnlyList<AsiPluginInfo> failedPlugins)
    {
        bool confirmed = await Dialogs.Confirm(this, "Disable failed plugins",
            $"Disable {failedPlugins.Count} plugin(s) that failed in the last run?\n\n"
            + string.Join("\n", failedPlugins.Take(8).Select(plugin => "• " + plugin.FileName))
            + "\n\nFiles are renamed to .asi.disabled; nothing is deleted.",
            "Disable", true);
        if (!confirmed)
        {
            return;
        }

        string path = GameFolder();
        int done = 0;
        var errors = new List<string>();
        BeginBusy("Disabling failed plugins…");
        try
        {
            foreach (AsiPluginInfo plugin in failedPlugins)
            {
                try
                {
                    await Task.Run(() => _viewModel.SetGamePluginEnabled(path, plugin.RelativePath, false));
                    done++;
                }
                catch (Exception exception) when (
                    exception is PackageException or IOException or UnauthorizedAccessException
                        or InvalidOperationException or FileNotFoundException)
                {
                    errors.Add(plugin.FileName + ": " + exception.Message);
                }
            }
        }
        finally
        {
            EndBusy();
        }

        RefreshGameIntegration();
        Notify($"Disabled {done} plugin(s).", errors.Count == 0 ? "good" : "warn");
        if (errors.Count > 0)
        {
            await Dialogs.Info(this, "Some plugins were not disabled",
                string.Join("\n", errors.Take(8)));
        }
    }

    private string PluginProvider(AsiPluginInfo plugin)
    {
        string name = plugin.FileName.EndsWith(".asi.disabled", StringComparison.OrdinalIgnoreCase)
            ? plugin.FileName[..^".disabled".Length]
            : plugin.FileName;
        foreach (ModRecord mod in _viewModel.Mods)
        {
            foreach (InstalledFile file in mod.InstalledFiles)
            {
                if (string.Equals(Path.GetFileName(file.Destination), name,
                        StringComparison.OrdinalIgnoreCase))
                {
                    return mod.Name;
                }
            }
        }

        return "";
    }

    /// <summary>
    /// Suggests a pinned plugin order from the mod load order. Only file names are written; nothing
    /// is enabled, disabled or loaded, and it is limited to a game folder that is the deploy target.
    /// </summary>
    private async Task AlignPluginOrderAsync()
    {
        string path = GameFolder();
        string target = Settings.TargetPath.Trim();
        bool aligned = path.Length > 0 && target.Length > 0
            && string.Equals(Path.TrimEndingDirectorySeparator(path),
                Path.TrimEndingDirectorySeparator(target), StringComparison.OrdinalIgnoreCase);
        if (!aligned)
        {
            await Dialogs.Info(this, "Pin plugin order",
                "The game folder and the deploy target must be the same folder, because plugin "
                + "provenance comes from the deployed files.");
            return;
        }

        var plugins = _viewModel.GamePlugins(path)
            .Select(plugin => plugin.FileName)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var ordered = new List<string>();
        foreach (ModRecord mod in _viewModel.LoadOrder)
        {
            foreach (InstalledFile file in mod.InstalledFiles)
            {
                string name = Path.GetFileName(file.Destination);
                if (plugins.Contains(name) && !ordered.Contains(name, StringComparer.OrdinalIgnoreCase))
                {
                    ordered.Add(name);
                }
            }
        }

        if (ordered.Count == 0)
        {
            await Dialogs.Info(this, "Pin plugin order",
                "No deployed plugin maps to a mod in the load order.");
            return;
        }

        bool confirmed = await Dialogs.Confirm(this, "Pin plugin order",
            $"Pin {ordered.Count} plugin(s) in this order?\n\n"
            + string.Join("\n", ordered.Take(12))
            + (ordered.Count > 12 ? $"\n+{ordered.Count - 12} more" : "")
            + "\n\nUnlisted plugins keep loading after these, alphabetically. "
            + "Nothing is enabled or disabled.",
            "Pin order");
        if (!confirmed)
        {
            return;
        }

        try
        {
            await Task.Run(() => _viewModel.SaveGameLoadOrder(path, ordered));
            RefreshGameIntegration();
            Notify("Plugin order pinned from the mod load order.", "good");
        }
        catch (Exception exception) when (
            exception is PackageException or IOException or UnauthorizedAccessException)
        {
            await Dialogs.Info(this, "Could not pin the plugin order", exception.Message);
        }
    }

    private async Task SetPluginEnabledAsync(AsiPluginInfo plugin, bool enabled)
    {
        string baseName = plugin.FileName.EndsWith(".asi.disabled", StringComparison.OrdinalIgnoreCase)
            ? plugin.FileName[..^".disabled".Length]
            : plugin.FileName;
        string targetName = enabled ? baseName : baseName + ".disabled";
        bool confirmed = await Dialogs.Confirm(this,
            enabled ? "Enable plugin" : "Disable plugin",
            $"Rename “{plugin.FileName}” to “{targetName}”?\n\n"
            + (enabled
                ? "The loader will load it on the next run."
                : "The loader will skip it on the next run.")
            + " No file contents are changed.",
            enabled ? "Enable" : "Disable");
        if (!confirmed)
        {
            return;
        }

        string path = GameFolder();
        try
        {
            await Task.Run(() => _viewModel.SetGamePluginEnabled(path, plugin.RelativePath, enabled));
            RefreshGameIntegration();
            Notify($"{(enabled ? "Enabled" : "Disabled")} {plugin.FileName}.", "good");
        }
        catch (Exception exception) when (
            exception is PackageException or IOException or UnauthorizedAccessException
                or InvalidOperationException or FileNotFoundException)
        {
            await Dialogs.Info(this, "Could not change the plugin", exception.Message);
        }
    }

    private async Task ApplyLoaderDelayAsync()
    {
        int delay = (int)Math.Clamp((double)(_gameDelayBox?.Value ?? 0m), 0, 10000);
        string path = GameFolder();
        try
        {
            await Task.Run(() =>
            {
                AsiConfig config = _viewModel.GameConfig(path);
                _viewModel.SaveGameLoaderConfig(path, config.SafeMode, delay);
            });
            RefreshGameIntegration();
            Notify($"Loader delay set to {delay} ms.", "good");
        }
        catch (Exception exception) when (exception is PackageException or IOException or UnauthorizedAccessException)
        {
            await Dialogs.Info(this, "Could not save the loader delay", exception.Message);
        }
    }

    private async Task LabelGameBuildAsync()    {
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
        string launcherPath = Settings.LauncherPath.Trim();
        GameDetection detection = _viewModel.DetectGame(path);
        if (!detection.IsGameFolder)
        {
            await Dialogs.Info(this, "Game integration", detection.Message);
            return;
        }

        if (_viewModel.GameRunning(path, launcherPath))
        {
            await Dialogs.Info(this, "Game integration", "The game is already running.");
            return;
        }

        string launcherName = launcherPath.Length > 0
            ? Path.GetFileName(launcherPath)
            : Path.GetFileName(detection.LauncherPath ?? "the game");
        string where = launcherPath.Length > 0
            ? Path.GetDirectoryName(launcherPath) ?? path
            : path;
        bool confirmed = await Dialogs.Confirm(
            this,
            "Launch game",
            $"Start {launcherName} from\n{where}?\n\n"
            + "This starts the game process, not a mod. The manager never launches it automatically.",
            confirmText: "Launch");
        if (!confirmed)
        {
            return;
        }

        try
        {
            GameLaunchResult result = await Task.Run(() => _viewModel.LaunchGame(path, launcherPath));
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
                + "Start the game once, then use View log. Probe mode runs no .asi file.");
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
                ? "Load every .asi in this folder the next time the game starts?\n\n"
                  + "Each .asi is native code and runs inside the game. Offline use only."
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
                "No run yet. Start the game once with the loader installed, then open this again.");
            return;
        }

        await Dialogs.Info(this, "VIMM loader log", tail);
    }

    private async Task MovePluginAsync(AsiPluginInfo plugin, int delta)
    {
        string path = GameFolder();
        List<string>? updated = await Task.Run(() =>
        {
            var names = _viewModel.GamePlugins(path).Select(item => item.FileName).ToList();
            if (names.Count == 0)
            {
                return null;
            }

            var pinned = _viewModel.GameLoadOrder(path).ToList();
            var effective = pinned.Where(name => names.Contains(name, StringComparer.OrdinalIgnoreCase))
                .Concat(names.Where(name => !pinned.Contains(name, StringComparer.OrdinalIgnoreCase)))
                .ToList();
            int index = effective.FindIndex(name =>
                string.Equals(name, plugin.FileName, StringComparison.OrdinalIgnoreCase));
            int target = index + delta;
            if (index < 0 || target < 0 || target >= effective.Count)
            {
                return null;
            }

            (effective[index], effective[target]) = (effective[target], effective[index]);
            return effective;
        });
        if (updated is null)
        {
            return;
        }

        try
        {
            await Task.Run(() => _viewModel.SaveGameLoadOrder(path, updated));
            RefreshGameIntegration();
        }
        catch (Exception exception) when (exception is PackageException or IOException or UnauthorizedAccessException)
        {
            await Dialogs.Info(this, "Could not save the plugin order", exception.Message);
        }
    }

    // -------------------------------------------------------------------- live
    private Control BuildGameLiveTab()
    {
        var root = Ui.VStack(14);

        var (statusCard, statusBody) = SectionCard("Live view", "Read-only while the game runs");
        _liveStatus = Ui.Muted("Checking…", true, 11.5);
        statusBody.Children.Add(_liveStatus);
        statusBody.Children.Add(Ui.Muted(
            "The manager never writes into a running game. Hot-reload plugins watch these folders; "
            + "this view only reads them so you can see what changed.",
            true, 10.5));
        var actions = new WrapPanel();
        actions.Children.Add(Spaced(Ui.Btn("Refresh", RefreshGameLive, "ghost chip")));
        actions.Children.Add(Spaced(Ui.Btn("Reset changed markers", () =>
        {
            _liveBaseline.Clear();
            RefreshGameLive();
        }, "ghost chip")));
        statusBody.Children.Add(actions);
        root.Children.Add(statusCard);

        var (stagedCard, stagedBody) = SectionCard("Staged changes",
            "Queued while the game runs; applied after it exits");
        _stagedInfo = Ui.Muted("", true, 11.5);
        stagedBody.Children.Add(_stagedInfo);
        var stagedActions = new WrapPanel();
        stagedActions.Children.Add(Spaced(Ui.Btn("Stage deploy", StageDeploy, "soft chip",
            "Queue a deploy of every enabled mod while the game runs")));
        _applyStagedButton = Ui.Btn("Apply now",
            () => Ui.RunGuarded(this, "Apply staged", ApplyStagedAsync),
            "ghost chip", "Blocked while the game runs");
        stagedActions.Children.Add(Spaced(_applyStagedButton));
        stagedActions.Children.Add(Spaced(Ui.Btn("Clear", ClearStaged, "link")));
        stagedBody.Children.Add(stagedActions);
        root.Children.Add(stagedCard);
        RenderStaged();

        var (pluginsCard, pluginsBody) = SectionCard("Plugins on disk");
        _livePlugins = Ui.VStack(4);
        pluginsBody.Children.Add(_livePlugins);
        root.Children.Add(pluginsCard);

        var (logCard, logBody) = SectionCard("Live logs", "The newest log beside the plugins is shown first");
        _liveLogCombo = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
        AutomationProperties.SetName(_liveLogCombo, "Log file to read");
        _liveLogCombo.SelectionChanged += (_, _) =>
        {
            if (!_liveLogUpdating)
            {
                RefreshGameLive();
            }
        };
        logBody.Children.Add(_liveLogCombo);
        _liveLog = Ui.Readout("No log file found beside the plugins.", 260);
        _liveLog.Margin = new Thickness(0, 8, 0, 0);
        logBody.Children.Add(_liveLog);
        root.Children.Add(logCard);

        return PageScroller(root);
    }

    private void RefreshGameLive() =>
        Ui.RunGuarded(this, "Live view", () => RefreshGameLiveAsync());

    /// <summary>
    /// Reads plugin metadata and the newest log without hashing whole files, so it can refresh
    /// while the game runs without competing for disk or the UI thread.
    /// </summary>
    private async Task RefreshGameLiveAsync()
    {
        if (_liveStatus is null || _liveRefreshing)
        {
            return;
        }

        int scan = ++_liveScan;
        _liveRefreshing = true;
        string path = GameFolder();
        string? selectedLog = _liveLogCombo.SelectedItem as string;
        bool running = false;
        var logs = new List<string>();
        var plugins = new List<LivePlugin>();
        string logText = "";
        try
        {
            (running, logs, plugins, logText) = await Task.Run(() =>
            {
                bool isRunning = path.Length > 0 && Directory.Exists(path)
                    && _viewModel.GameRunning(path);
                var foundLogs = new List<string>();
                var foundPlugins = new List<LivePlugin>();
                if (path.Length == 0 || !Directory.Exists(path))
                {
                    return (isRunning, foundLogs, foundPlugins, "");
                }

                foreach (string folder in GameIntegration.PluginFolders(path))
                {
                    try
                    {
                        foreach (string file in Directory.EnumerateFiles(folder, "*.log",
                                     SearchOption.TopDirectoryOnly))
                        {
                            foundLogs.Add(file);
                        }

                        foreach (string file in Directory.EnumerateFiles(folder))
                        {
                            string name = Path.GetFileName(file);
                            bool disabled = name.EndsWith(".asi.disabled", StringComparison.OrdinalIgnoreCase);
                            bool enabled = name.EndsWith(".asi", StringComparison.OrdinalIgnoreCase);
                            if (!disabled && !enabled)
                            {
                                continue;
                            }

                            var info = new FileInfo(file);
                            foundPlugins.Add(new LivePlugin(
                                Path.GetRelativePath(path, file).Replace('\\', '/'),
                                !disabled,
                                info.Length,
                                info.LastWriteTime));
                        }
                    }
                    catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                    {
                        // A folder that cannot be listed contributes nothing.
                    }
                }

                string? logPath = selectedLog is not null && File.Exists(selectedLog)
                    ? selectedLog
                    : foundLogs.OrderByDescending(File.GetLastWriteTime).FirstOrDefault();
                string tail = "";
                if (logPath is not null)
                {
                    try
                    {
                        tail = string.Join(Environment.NewLine, File.ReadLines(logPath).TakeLast(60));
                    }
                    catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                    {
                        tail = "The log could not be read: " + exception.Message;
                    }
                }

                return (isRunning, foundLogs, foundPlugins, tail);
            });
        }
        finally
        {
            _liveRefreshing = false;
        }

        if (scan != _liveScan || _liveStatus is null)
        {
            return;
        }

        _liveStatus.Text = running
            ? "Game is running · refreshing every few seconds · read-only"
            : "Game is not running · press Refresh, or start the game";
        _liveStatus.Foreground = Ui.Brush(running ? "GoodBrush" : "MutedBrush");

        var orderedLogs = logs.OrderByDescending(File.GetLastWriteTime).ToList();
        _liveLogUpdating = true;
        try
        {
            _liveLogCombo.ItemsSource = orderedLogs;
            _liveLogCombo.SelectedItem = selectedLog is not null && orderedLogs.Contains(selectedLog)
                ? selectedLog
                : orderedLogs.FirstOrDefault();
        }
        finally
        {
            _liveLogUpdating = false;
        }

        _liveLog.Text = logText.Length == 0
            ? "No log file found beside the plugins."
            : logText;

        if (_liveBaseline.Count == 0)
        {
            _liveBaseline = plugins.ToDictionary(
                plugin => plugin.RelativePath,
                plugin => (plugin.Bytes, plugin.LastWrite),
                StringComparer.OrdinalIgnoreCase);
        }

        RenderLivePlugins(plugins);
        EnsureLiveTimer(running && IsActiveTab(Pages.Game, Tabs.GameLive));
        _gameRunningNow = running;
        RenderStaged();
    }

    private void RenderLivePlugins(IReadOnlyList<LivePlugin> plugins)
    {
        if (_livePlugins is null)
        {
            return;
        }

        Ui.Clear(_livePlugins);
        if (plugins.Count == 0)
        {
            _livePlugins.Children.Add(Ui.Muted("No plugins found in the game folder.", true, 11));
            return;
        }

        foreach (LivePlugin plugin in plugins.Take(60))
        {
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto") };
            row.Children.Add(Ui.Text(plugin.RelativePath, null, true, 12));

            bool changed = _liveBaseline.TryGetValue(plugin.RelativePath, out var baseline)
                && (baseline.Bytes != plugin.Bytes || baseline.LastWrite != plugin.LastWrite);
            var badges = new WrapPanel();
            badges.Children.Add(Ui.Badge(plugin.Enabled ? "Enabled" : "Disabled",
                plugin.Enabled ? "good" : "warn"));
            if (changed)
            {
                badges.Children.Add(Ui.Badge("Changed on disk", "accent"));
            }

            Grid.SetColumn(badges, 1);
            row.Children.Add(badges);

            var meta = Ui.Muted($"{FormatBytes(plugin.Bytes)} · {plugin.LastWrite:HH:mm:ss}", false, 10.5);
            meta.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(meta, 2);
            row.Children.Add(meta);

            _livePlugins.Children.Add(Ui.Inset(row, new Thickness(11, 7)));
        }

        if (plugins.Count > 60)
        {
            _livePlugins.Children.Add(Ui.Muted($"+{plugins.Count - 60} more plugin(s).", true, 11));
        }
    }

    private void EnsureLiveTimer(bool active)
    {
        if (!active)
        {
            _liveTimer?.Stop();
            return;
        }

        if (_liveTimer is null)
        {
            _liveTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
            _liveTimer.Tick += (_, _) =>
            {
                if (!IsActiveTab(Pages.Game, Tabs.GameLive))
                {
                    _liveTimer?.Stop();
                    return;
                }

                Ui.RunGuarded(this, "Live view", () => RefreshGameLiveAsync());
            };
        }

        if (!_liveTimer.IsEnabled)
        {
            _liveTimer.Start();
        }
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
        folderBody.Children.Add(Ui.Btn("Open backup folder",
            () => OpenFolderInExplorer(_services.Manager.SaveGames.BackupRoot), "ghost chip",
            "Per-profile save backups, stored locally"));
        root.Children.Add(folderCard);

        var (backupCard, backupBody) = SectionCard("Backups",
            "Per profile, stored in the local data folder.");
        backupBody.Children.Add(Ui.Muted(
            "Backing up copies the save folder into the data root. Restoring verifies every file first and "
            + "backs up the current saves before writing, so it is reversible.",
            true, 11.5));
        backupBody.Children.Add(Ui.Toggle(
            "Back up saves before switching profiles",
            Settings.BackupSavesBeforeProfileSwitch,
            value =>
            {
                Settings.BackupSavesBeforeProfileSwitch = value;
                _services.Settings.Save();
            },
            "Uses the save folder above when it exists. The backup is stored under the profile being switched to.",
            "On", "Off"));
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

    private void RefreshSaves() =>
        Ui.RunGuarded(this, "Save backups", RefreshSavesAsync);

    private async Task RefreshSavesAsync()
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
        _saveInfo.Text = "Reading save backups…";
        IReadOnlyList<SaveBackupInfo> backups;
        try
        {
            backups = await Task.Run(() => _services.Manager.SaveGames.List(profileId));
        }
        catch (Exception exception)
        {
            if (_saveInfo is not null)
            {
                _saveInfo.Text = "Could not list save backups: " + exception.Message;
            }

            return;
        }

        if (_saveListPanel is null || _saveInfo is null)
        {
            return;
        }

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
        var actions = new WrapPanel();
        actions.Children.Add(Spaced(Ui.Btn("Refresh", RefreshSessions, "ghost chip")));
        actions.Children.Add(Spaced(Ui.BusyBtn("Create diagnostics bundle", CreateDiagnosticsBundleAsync,
            "soft chip", "Local ZIP of logs, session summaries and a redacted snapshot; nothing is uploaded")));
        body.Children.Add(actions);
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
