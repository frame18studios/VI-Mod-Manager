using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using ViModManager.Core;
using ViModManager.Models;

namespace ViModManager.Views;

public partial class MainWindow
{
    private Border _homeStatusPill = null!;
    private TextBlock _homeStateText = null!;
    private TextBlock _homeTargetText = null!;
    private TextBlock _homeProfileText = null!;
    private TextBlock _homeGameText = null!;
    private Button _homeUndoButton = null!;
    private Border? _homeChecklistCard;
    private StackPanel _homeChecklist = null!;

    private Control BuildOverviewPage()
    {
        var root = Ui.VStack(14);
        root.Children.Add(BuildHomeHero());
        root.Children.Add(BuildMetricsCard());
        root.Children.Add(BuildLowerCards());
        root.Children.Add(BuildSetupChecklistCard());
        return PageScroller(root);
    }

    /// <summary>State first: what the workspace looks like now and the next actions.</summary>
    private Border BuildHomeHero()
    {
        var body = Ui.VStack(9);

        var top = Ui.HStack(10);
        _homeStatusPill = Ui.StatusPill("VANILLA", "neutral");
        top.Children.Add(_homeStatusPill);
        _homeStateText = Ui.Text("", null, true, 14, FontWeight.SemiBold);
        _homeStateText.VerticalAlignment = VerticalAlignment.Center;
        top.Children.Add(_homeStateText);
        body.Children.Add(top);

        _homeTargetText = Ui.Muted("", true, 11.5);
        _homeProfileText = Ui.Muted("", true, 11.5);
        _homeGameText = Ui.Muted("", true, 11.5);
        body.Children.Add(_homeTargetText);
        body.Children.Add(_homeProfileText);
        body.Children.Add(_homeGameText);

        var actions = new WrapPanel();
        actions.Margin = new Thickness(0, 3, 0, 0);
        actions.Children.Add(Spaced(Ui.BusyBtn("Deploy enabled", LoadAllAsync, "primary chip",
            "Deploy every enabled mod in load order (Ctrl+D).", Icons.Deploy)));
        actions.Children.Add(Spaced(Ui.BusyBtn("Open game", LaunchGameAsync, "soft chip",
            "Start the game from the game folder. Never automatic.", Icons.Zap)));
        actions.Children.Add(Spaced(Ui.BusyBtn("Unload all", UnloadAllAsync, "ghost chip",
            "Restore every backed-up file and unload all mods.")));
        _homeUndoButton = Ui.BusyBtn("Undo", UndoLastAsync, "ghost chip",
            "Undo the last reversible action (Ctrl+Z).");
        actions.Children.Add(Spaced(_homeUndoButton));
        body.Children.Add(actions);

        return Ui.Panel(body, "panel-accent");
    }

    private Border BuildMetricsCard()
    {
        var body = Ui.VStack(10);

        var metrics = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*,*,*") };
        AddStatTile(metrics, 0, Icons.Library, "Mods", _statLibrary = Ui.Stat("0", true),
            () => Go(Pages.Library), "Open the mod library");
        AddStatTile(metrics, 1, Icons.Check, "Enabled", _statEnabled = Ui.Stat("0"),
            () => Go(Pages.Library), "Show enabled mods");
        AddStatTile(metrics, 2, Icons.Deploy, "Deployed", _statLoaded = Ui.Stat("0"),
            () => GoTab(Pages.Library, Tabs.LibraryMods), "Show deployed mods");
        AddStatTile(metrics, 3, Icons.Customization, "Values", _statVariables = Ui.Stat("0"),
            () => Go(Pages.Library), "Open mod configuration");
        body.Children.Add(metrics);

        return Ui.Panel(body, "panel");
    }

    private Grid BuildLowerCards()
    {
        var lower = new Grid { ColumnDefinitions = new ColumnDefinitions("1.15*,*") };

        var checksBody = Ui.VStack(10);
        var checksHeader = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        checksHeader.Children.Add(Ui.H2("Needs attention"));
        var health = Ui.Btn("Health →", () => GoTab(Pages.Home, Tabs.HomeHealth), "link");
        health.HorizontalAlignment = HorizontalAlignment.Right;
        health.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(health, 1);
        checksHeader.Children.Add(health);
        checksBody.Children.Add(checksHeader);
        checksBody.Children.Add(Ui.Rule(2, 2));
        _healthContainer = Ui.VStack(8);
        checksBody.Children.Add(_healthContainer);
        lower.Children.Add(Ui.Panel(checksBody, "panel"));

        var activityBody = Ui.VStack(10);
        var actHeader = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        actHeader.Children.Add(Ui.H2("Recent activity"));
        var viewAll = Ui.Btn("View all →", () => GoTab(Pages.Activity, Tabs.ActivityHistory), "link");
        viewAll.HorizontalAlignment = HorizontalAlignment.Right;
        Grid.SetColumn(viewAll, 1);
        actHeader.Children.Add(viewAll);
        activityBody.Children.Add(actHeader);
        activityBody.Children.Add(Ui.Rule(2, 2));
        _activityPanel = Ui.VStack(4);
        activityBody.Children.Add(_activityPanel);

        var activity = Ui.Panel(activityBody, "panel-soft");
        activity.Margin = new Thickness(14, 0, 0, 0);
        Grid.SetColumn(activity, 1);
        lower.Children.Add(activity);

        return lower;
    }

    private Border BuildSetupChecklistCard()
    {
        var body = Ui.VStack(8);
        body.Children.Add(Ui.SectionHeader("Finish setup",
            "Hidden once the target, game folder and first mod are in place."));
        _homeChecklist = Ui.VStack(6);
        body.Children.Add(_homeChecklist);
        _homeChecklistCard = Ui.Panel(body, "panel-soft");
        return _homeChecklistCard;
    }

    private void AddStatTile(Grid grid, int column, string icon, string title, TextBlock value,
        Action? click = null, string? tip = null)
    {
        var header = Ui.HStack(6);
        header.Children.Add(Icons.Tinted(icon, 13, "AccentBrush"));
        header.Children.Add(Ui.Overline(title));

        var body = Ui.VStack(4);
        body.Children.Add(header);
        body.Children.Add(value);

        Control tile;
        if (click is null)
        {
            var border = new Border { Child = body };
            border.Classes.Add("stat-tile");
            tile = border;
        }
        else
        {
            var button = new Button
            {
                Content = body,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                VerticalContentAlignment = VerticalAlignment.Top,
                IsTabStop = true,
            };
            button.Classes.Add("stat-tile");
            button.Click += (_, _) => click();
            AutomationProperties.SetName(button, $"{title}: {value.Text}. Open.");
            if (tip is not null)
            {
                ToolTip.SetTip(button, tip);
                AutomationProperties.SetHelpText(button, tip);
            }

            tile = button;
        }

        tile.Margin = new Thickness(column == 0 ? 0 : 5, 0, column == 3 ? 0 : 5, 0);
        Grid.SetColumn(tile, column);
        grid.Children.Add(tile);
    }

    private void RefreshOverview()
    {
        if (_statLibrary is null)
        {
            return;
        }

        var mods = _viewModel.Mods;
        _statLibrary.Text = mods.Count.ToString(CultureInfo.InvariantCulture);
        _statEnabled.Text = mods.Count(mod => mod.Enabled).ToString(CultureInfo.InvariantCulture);
        _statLoaded.Text = mods.Count(mod => mod.Installed).ToString(CultureInfo.InvariantCulture);
        _statVariables.Text = mods.Sum(SafeVariableCount).ToString(CultureInfo.InvariantCulture);

        if (_homeStatusPill is not null)
        {
            GameState state = ComputeGameState();
            Ui.SetStatusPill(_homeStatusPill, state.StatusText, state.StatusTone);
            _homeStateText.Text = state.DeploymentText;
            _homeTargetText.Text = state.TargetText;
            _homeProfileText.Text = state.ProfileText;
            _homeGameText.Text = state.GameText;
            string? undo = _viewModel.UndoLabel;
            _homeUndoButton.IsEnabled = undo is not null;
            _homeUndoButton.Content = undo is null ? "Undo" : "Undo: " + undo;
            AutomationProperties.SetName(_homeUndoButton, undo is null ? "Undo" : "Undo " + undo);
        }

        Ui.Clear(_healthContainer);
        if (_healthScanning)
        {
            _healthContainer.Children.Add(Ui.Muted("Scanning deployed files…", true, 11));
        }

        HealthSnapshot snapshot = BuildHealthSnapshot();
        if (snapshot.IsClean)
        {
            var okRow = Ui.HStack(9);
            okRow.Children.Add(Icons.Tinted(Icons.Check, 15, "GoodBrush"));
            okRow.Children.Add(Ui.Text("Ready to deploy.", null, true, 12.5));
            _healthContainer.Children.Add(Ui.Inset(okRow, new Thickness(13)));
        }
        else
        {
            foreach (HealthIssue issue in snapshot.Issues.Take(6))
            {
                _healthContainer.Children.Add(BuildHealthIssueRow(issue));
            }

            if (snapshot.Issues.Count > 6)
            {
                _healthContainer.Children.Add(Ui.Muted(
                    $"+{snapshot.Issues.Count - 6} more item(s). Open Health for the full list.", true, 11));
            }
        }

        RefreshSetupChecklist();

        if (IsActiveTab(Pages.Home, Tabs.HomeOverview))
        {
            KickHealthScan();
        }

        Ui.Clear(_activityPanel);
        var entries = _services.History.Current.Entries.Take(7).ToList();
        if (entries.Count == 0)
        {
            _activityPanel.Children.Add(Ui.Muted("Nothing yet.", true));
            return;
        }

        foreach (var entry in entries)
        {
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };
            var dot = new Border
            {
                Width = 6,
                Height = 6,
                CornerRadius = new CornerRadius(3),
                Background = Ui.Brush("AccentBrush"),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 9, 0),
            };
            row.Children.Add(dot);

            var info = Ui.VStack(1);
            info.Children.Add(Ui.Text($"{entry.Action} · {entry.Mod}", null, true, 12.5,
                Avalonia.Media.FontWeight.SemiBold));
            if (!string.IsNullOrWhiteSpace(entry.Detail))
            {
                info.Children.Add(Ui.Muted(entry.Detail, true, 10.5));
            }

            Grid.SetColumn(info, 1);
            row.Children.Add(info);

            string shortTime = entry.Time.Length >= 16 ? entry.Time[11..16] : entry.Time;
            var time = Ui.Mono(shortTime);
            time.Margin = new Thickness(8, 0, 0, 0);
            time.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(time, 2);
            row.Children.Add(time);

            _activityPanel.Children.Add(Ui.Inset(row, new Thickness(11, 7)));
        }
    }

    private void RefreshSetupChecklist()
    {
        if (_homeChecklist is null || _homeChecklistCard is null)
        {
            return;
        }

        Ui.Clear(_homeChecklist);
        string target = Settings.TargetPath.Trim();
        bool targetReady = target.Length > 0 && Directory.Exists(target);
        string game = GameFolder();
        bool gameReady = game.Length > 0 && Directory.Exists(game);
        int modCount = _viewModel.Mods.Count;

        if (targetReady && gameReady && modCount > 0)
        {
            _homeChecklistCard.IsVisible = false;
            return;
        }

        _homeChecklistCard.IsVisible = true;
        AddChecklistRow("Target folder", targetReady,
            targetReady ? target : "Choose where deployed files go.",
            "Choose…", () => Go(Pages.Target));
        AddChecklistRow("Game folder", gameReady,
            gameReady ? game : "Optional: needed for loader, launch and save tools.",
            "Set up…", () => GoTab(Pages.Game, Tabs.GameIntegration));
        AddChecklistRow("First mod", modCount > 0,
            modCount > 0 ? $"{modCount} mod(s) in the library." : "Import a package, folder or link.",
            "Add mods…", () => Ui.RunGuarded(this, "Add mods", ShowAddModsAsync));
    }

    private void AddChecklistRow(string title, bool done, string detail, string actionLabel, Action action)
    {
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };
        var icon = Icons.Tinted(done ? Icons.Check : Icons.Info, 14, done ? "GoodBrush" : "MutedBrush");
        icon.Margin = new Thickness(0, 2, 10, 0);
        row.Children.Add(icon);

        var info = Ui.VStack(1);
        info.Children.Add(Ui.Text(title, null, false, 12.5, Avalonia.Media.FontWeight.SemiBold));
        info.Children.Add(Ui.Muted(detail, true, 10.5));
        Grid.SetColumn(info, 1);
        row.Children.Add(info);

        if (!done)
        {
            var button = Ui.Btn(actionLabel, action, "link");
            button.VerticalAlignment = VerticalAlignment.Center;
            button.Margin = new Thickness(10, 0, 0, 0);
            Grid.SetColumn(button, 2);
            row.Children.Add(button);
        }

        _homeChecklist.Children.Add(row);
    }

    private int SafeVariableCount(Models.ModRecord mod)
    {
        try
        {
            return _viewModel.ConfigValues(mod).Count;
        }
        catch (Exception)
        {
            return mod.Config.Count;
        }
    }
}
