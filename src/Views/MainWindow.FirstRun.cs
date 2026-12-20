using System;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Platform.Storage;
using ViModManager.Core;

namespace ViModManager.Views;

public partial class MainWindow
{
    /// <summary>
    /// Runs once the window can host dialogs. The first-run wizard only appears when setup was
    /// never finished/skipped and no target folder is saved; it never blocks using the app.
    /// </summary>
    private async void OnWindowOpened(object? sender, EventArgs e)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            AppLog.Info("Startup: window opened; building the first page.");
            Go(_pageIndex);
            AppLog.Info($"Startup: first page ready in {watch.ElapsedMilliseconds} ms.");
            ApplyWindowChrome();
            if (Settings.ShouldShowFirstRun())
            {
                await ShowFirstRunAsync();
            }
        }
        catch (Exception exception)
        {
            NotifyError("Startup", exception);
        }
    }

    private async Task<string?> PickFolderAsync(string title)
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = title,
            AllowMultiple = false,
        });
        return folders.Count == 0 ? null : folders[0].TryGetLocalPath();
    }

    /// <summary>
    /// Three optional decisions: where mods deploy, where the game lives and how the app looks.
    /// It only saves local settings; nothing is written outside the folders the user picks.
    /// </summary>
    private async Task ShowFirstRunAsync()
    {
        Window dialog = CreateStudioWindow("Welcome to VI Mod Manager", 700, out StackPanel body);
        body.Children.Add(Ui.Banner(
            "info",
            "Local only",
            "No account, no telemetry and no background network. Everything is stored on this computer."));

        var gameBox = Ui.Field("The game folder", Settings.GamePath);
        var gameInfo = Ui.Muted("", true, 11);
        var gameBrowse = Ui.BusyBtn("Browse…", async () =>
        {
            if (await PickFolderAsync("Select the game folder") is { } chosen)
            {
                gameBox.Text = chosen;
            }
        }, "ghost chip");
        gameBrowse.Margin = new Thickness(8, 0, 0, 0);
        var gameDetect = Ui.Btn("Detect", () =>
        {
            GameDetection detection = _viewModel.DetectGame(gameBox.Text?.Trim());
            gameInfo.Text = detection.Message;
        }, "soft chip", "Check the typed folder for a supported game");
        gameDetect.Margin = new Thickness(8, 0, 0, 0);
        var launcherBox = Ui.Field("Optional: launcher executable", Settings.LauncherPath);
        var gameRunning = Ui.BusyBtn("Use running", async () =>
        {
            string? executable = await Task.Run(() => _viewModel.RunningGameExecutable());
            if (executable is null)
            {
                gameInfo.Text = "No running game or launcher was found.";
                return;
            }

            string? folder = System.IO.Path.GetDirectoryName(executable);
            if (folder is not null)
            {
                gameBox.Text = folder;
            }

            launcherBox.Text = executable;
            gameInfo.Text = "Detected from a running process: " + executable;
        }, "ghost chip", "Fill the game folder and launcher from a running game");
        gameRunning.Margin = new Thickness(8, 0, 0, 0);
        var gameRow = Ui.VStack(8);
        gameRow.Children.Add(gameBox);
        var gameButtons = new WrapPanel();
        gameButtons.Children.Add(Spaced(gameBrowse));
        gameButtons.Children.Add(Spaced(gameDetect));
        gameButtons.Children.Add(Spaced(gameRunning));
        gameRow.Children.Add(gameButtons);
        body.Children.Add(Ui.FormField(
            "Game folder",
            "Where the game lives. Deployed mod files go here too.",
            gameRow));
        body.Children.Add(gameInfo);

        var launcherPick = Ui.BusyBtn("Pick EXE…", async () =>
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
            string? picked = files.Count == 0 ? null : files[0].TryGetLocalPath();
            if (picked is not null)
            {
                launcherBox.Text = picked;
            }
        }, "ghost chip");
        var launcherRow = Ui.VStack(8);
        launcherRow.Children.Add(launcherBox);
        var launcherButtons = new WrapPanel();
        launcherButtons.Children.Add(Spaced(launcherPick));
        launcherRow.Children.Add(launcherButtons);
        body.Children.Add(Ui.FormField(
            "Launcher path",
            "Optional. The EXE you start the game with; it can be outside the game folder.",
            launcherRow));

        var presetNames = ThemeManager.Presets.Select(preset => preset.Name).ToList();
        var presetDrop = Ui.Drop(
            presetNames,
            presetNames.FirstOrDefault(name =>
                string.Equals(name, Settings.ThemePreset, StringComparison.OrdinalIgnoreCase)) ?? presetNames[0],
            value =>
            {
                var preset = ThemeManager.Presets.FirstOrDefault(item =>
                    string.Equals(item.Name, value, StringComparison.OrdinalIgnoreCase));
                if (preset is null)
                {
                    return;
                }

                ThemeManager.ApplyPreset(_services.Settings.Current, preset);
                ThemeManager.Apply(_services.Settings.Current);
                _services.Settings.Save();
            },
            "Theme preset");
        body.Children.Add(Ui.FormField(
            "Theme",
            "Applies immediately. Every preset can be changed later in Settings → Appearance.",
            presetDrop));

        var error = Ui.Muted("", true, 11.5);
        body.Children.Add(error);

        var finish = Ui.Btn("Finish setup", () =>
        {
            string game = gameBox.Text?.Trim() ?? "";
            if (game.Length == 0)
            {
                error.Text = "Choose the game folder, or skip for now.";
                gameBox.Focus();
                return;
            }

            if (!System.IO.Directory.Exists(game))
            {
                error.Text = "That game folder does not exist.";
                gameBox.Focus();
                return;
            }

            string launcher = launcherBox.Text?.Trim() ?? "";
            if (launcher.Length > 0
                && (!System.IO.File.Exists(launcher)
                    || !string.Equals(System.IO.Path.GetExtension(launcher), ".exe",
                        StringComparison.OrdinalIgnoreCase)))
            {
                error.Text = "The launcher must be an existing .exe file.";
                launcherBox.Focus();
                return;
            }

            Settings.GamePath = game;
            Settings.LauncherPath = launcher;
            Settings.TargetPath = game;
            Settings.RememberTarget(game);
            Settings.RememberGameFolder(game);
            Settings.FirstRunCompleted = true;
            _services.Settings.Save();
            dialog.Close();
            Go(Pages.Home);
            RefreshAll();
            Notify("Setup complete. Your library is ready for the first mod.", "good");
        }, "primary");
        finish.HorizontalAlignment = HorizontalAlignment.Right;

        var skip = Ui.Btn("Skip for now", () =>
        {
            Settings.FirstRunCompleted = true;
            _services.Settings.Save();
            dialog.Close();
            Notify("You can finish setup any time: Home shows what is still missing.", "info");
        }, "ghost");

        var footer = Ui.HStack(8);
        footer.HorizontalAlignment = HorizontalAlignment.Right;
        footer.Children.Add(skip);
        footer.Children.Add(finish);
        body.Children.Add(Ui.Rule(6, 2));
        body.Children.Add(footer);

        dialog.KeyDown += (_, args) =>
        {
            if (args.Key == Avalonia.Input.Key.Escape)
            {
                args.Handled = true;
                dialog.Close();
            }
        };
        dialog.Opened += (_, _) => gameBox.Focus();
        await dialog.ShowDialog(this);
    }
}
