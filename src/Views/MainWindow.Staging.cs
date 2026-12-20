using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Threading;
using ViModManager.Models;

namespace ViModManager.Views;

public partial class MainWindow
{
    private bool _stagedDeployAll;
    private readonly List<string> _stagedModIds = new();
    private DispatcherTimer? _gameExitWatcher;
    private bool _gameWatcherArmed;
    private bool _gameWasRunning;
    private bool _gameRunningNow;
    private TextBlock _stagedInfo = null!;
    private Button _applyStagedButton = null!;

    private bool IsGameRunningNow()
    {
        string path = GameFolder();
        return path.Length > 0 && Directory.Exists(path) && _viewModel.GameRunning(path);
    }

    /// <summary>
    /// Queues a deploy of every enabled mod while the game is running. Nothing is written: the
    /// queue is applied only after the game exits (and after a confirmation), because the manager
    /// never writes into a running game.
    /// </summary>
    private void StageDeploy()
    {
        _gameRunningNow = IsGameRunningNow();
        if (!_gameRunningNow)
        {
            Notify("The game is not running, so nothing needs staging. Use Deploy enabled.", "info");
            return;
        }

        _stagedDeployAll = true;
        _stagedModIds.Clear();
        _stagedModIds.AddRange(_viewModel.Mods
            .Where(mod => mod.Enabled && !mod.Installed)
            .Select(mod => mod.Id));
        RenderStaged();
        StartGameExitWatcher();
        Notify("Deployment staged. It is offered when the game exits.", "info");
    }

    private void ClearStaged()
    {
        _stagedDeployAll = false;
        _stagedModIds.Clear();
        _gameExitWatcher?.Stop();
        _gameWatcherArmed = false;
        RenderStaged();
    }

    private async Task ApplyStagedAsync()
    {
        if (_gameRunningNow)
        {
            await Dialogs.Info(this, "Staged changes",
                "Close the game first; the manager never writes into a running game.");
            return;
        }

        if (!_stagedDeployAll && _stagedModIds.Count == 0)
        {
            return;
        }

        await LoadAllAsync();
        ClearStaged();
    }

    private void StartGameExitWatcher()
    {
        _gameRunningNow = IsGameRunningNow();
        _gameWasRunning = _gameRunningNow;
        _gameWatcherArmed = true;
        if (_gameExitWatcher is null)
        {
            _gameExitWatcher = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
            _gameExitWatcher.Tick += (_, _) =>
                Ui.RunGuarded(this, "Staged deployment", GameExitTickAsync);
        }

        if (!_gameExitWatcher.IsEnabled)
        {
            _gameExitWatcher.Start();
        }
    }

    private async Task GameExitTickAsync()
    {
        bool running = await Task.Run(IsGameRunningNow);
        _gameRunningNow = running;
        RenderStaged();
        if (!_gameWatcherArmed)
        {
            _gameWasRunning = running;
            return;
        }

        if (_gameWasRunning && !running)
        {
            _gameExitWatcher?.Stop();
            _gameWatcherArmed = false;
            _gameWasRunning = false;
            bool apply = await Dialogs.Confirm(this, "Game closed",
                "The game has exited. Apply the staged deployment now?", "Apply");
            if (apply)
            {
                await ApplyStagedAsync();
            }
            else
            {
                Notify("Staged changes kept. Use Apply now when ready.", "info");
            }

            return;
        }

        _gameWasRunning = running;
    }

    private void RenderStaged()
    {
        if (_stagedInfo is null)
        {
            return;
        }

        bool hasStaged = _stagedDeployAll || _stagedModIds.Count > 0;
        int count = _stagedDeployAll ? _viewModel.Mods.Count(mod => mod.Enabled) : _stagedModIds.Count;
        _stagedInfo.Text = hasStaged
            ? $"{count} mod(s) queued for deploy"
              + (_gameRunningNow ? " · waiting for the game to exit" : " · ready to apply")
            : "Nothing staged. Stage a deploy while the game runs and it is offered when it exits "
              + "(kept until the app closes).";
        if (_applyStagedButton is not null)
        {
            _applyStagedButton.IsEnabled = hasStaged && !_gameRunningNow;
        }
    }
}
