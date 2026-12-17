using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using ViModManager.Core;
using ViModManager.Models;

namespace ViModManager.Views;

public partial class MainWindow
{
    private Control BuildOverviewPage()
    {
        var root = Ui.VStack(14);

        root.Children.Add(BuildMetricsCard());
        root.Children.Add(BuildLowerCards());
        return PageScroller(root);
    }

    private Border BuildMetricsCard()
    {
        var body = Ui.VStack(10);

        var metrics = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*,*,*") };
        AddStatTile(metrics, 0, Icons.Library, "Packages", _statLibrary = Ui.Stat("0", true));
        AddStatTile(metrics, 1, Icons.Check, "Enabled", _statEnabled = Ui.Stat("0"));
        AddStatTile(metrics, 2, Icons.Deploy, "Deployed", _statLoaded = Ui.Stat("0"));
        AddStatTile(metrics, 3, Icons.Customization, "Values", _statVariables = Ui.Stat("0"));
        body.Children.Add(metrics);

        return Ui.Panel(body, "panel");
    }

    private Grid BuildLowerCards()
    {
        var lower = new Grid { ColumnDefinitions = new ColumnDefinitions("1.15*,*") };

        var checksBody = Ui.VStack(10);
        checksBody.Children.Add(Ui.SectionHeader("Checks"));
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

    private static void AddStatTile(Grid grid, int column, string icon, string title, TextBlock value)
    {
        var header = Ui.HStack(6);
        header.Children.Add(Icons.Tinted(icon, 13, "AccentBrush"));
        header.Children.Add(Ui.Overline(title));

        var body = Ui.VStack(4);
        body.Children.Add(header);
        body.Children.Add(value);

        var tile = new Border { Child = body };
        tile.Classes.Add("stat-tile");
        tile.Margin = new Thickness(column == 0 ? 0 : 5, 0, column == 3 ? 0 : 5, 0);
        Grid.SetColumn(tile, column);
        grid.Children.Add(tile);
    }

    private void RefreshOverview()
    {
        var mods = _viewModel.Mods;
        _statLibrary.Text = mods.Count.ToString(CultureInfo.InvariantCulture);
        _statEnabled.Text = mods.Count(mod => mod.Enabled).ToString(CultureInfo.InvariantCulture);
        _statLoaded.Text = mods.Count(mod => mod.Installed).ToString(CultureInfo.InvariantCulture);
        _statVariables.Text = mods.Sum(SafeVariableCount).ToString(CultureInfo.InvariantCulture);

        Ui.Clear(_healthContainer);
        var checks = new List<(string Text, string? ActionLabel, Action? Action, bool IsWarning)>();

        if (_viewModel.HasCorruptJournal)
        {
            checks.Add((
                "Transaction record unreadable: " + _viewModel.RecoveryWarning,
                "Acknowledge",
                () =>
                {
                    _viewModel.AcknowledgeCorruptJournal();
                    RefreshAll();
                },
                true));
        }
        else if (_viewModel.RecoveryWarning is { } recovery)
        {
            Action openLog = () =>
            {
                string? log = AppLog.FilePath;
                if (log is not null)
                {
                    OpenFolderInExplorer(Path.GetDirectoryName(log)!);
                }
                else
                {
                    GoTab(Pages.Activity, Tabs.ActivityHistory);
                }
            };
            checks.Add(("Interrupted operation: " + recovery, "Open log →", openLog, true));
        }

        string target = Settings.TargetPath.Trim();

        // Baseline drift: a deployed file changed or vanished outside the manager.
        if (target.Length > 0 && Directory.Exists(target))
        {
            int driftedMods = 0;
            int driftedFiles = 0;
            foreach (var deployed in mods.Where(mod => mod.Installed))
            {
                BaselineDrift drift = _viewModel.BaselineDrift(deployed, target);
                if (drift.IsDrifted)
                {
                    driftedMods++;
                    driftedFiles += drift.Files.Count;
                }
            }

            if (driftedMods > 0)
            {
                checks.Add((
                    $"{driftedFiles} file(s) in {driftedMods} package(s) changed outside the app.",
                    "Health →", () => GoTab(Pages.Home, Tabs.HomeHealth), true));
            }
        }

        if (mods.Count == 0)
        {
            checks.Add(("No packages yet.", "Add mods →", () => _ = ShowAddModsAsync(), false));
        }

        if (target.Length == 0)
        {
            checks.Add(("No target folder.", "Set folder →", () => Go(Pages.Target), true));
        }
        else if (!Directory.Exists(target))
        {
            checks.Add(("Target folder is missing.", "Fix →", () => Go(Pages.Target), true));
        }

        int conflicts = _viewModel.Conflicts().Count;
        if (conflicts > 0)
        {
            checks.Add(($"{conflicts} path overlap(s).", "Load order →", () => Go(Pages.LoadOrder), true));
        }

        int missing = mods.Count(mod => !File.Exists(Path.Combine(_services.ModsDir, mod.Package)));
        if (missing > 0)
        {
            checks.Add(($"{missing} archive(s) missing.", "Library →", () => Go(Pages.Library), true));
        }

        int duplicates = mods
            .Where(mod => mod.Sha256.Length > 0)
            .GroupBy(mod => mod.Sha256, StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() > 1)
            .Sum(group => group.Count() - 1);
        if (duplicates > 0)
        {
            checks.Add(($"{duplicates} duplicate package(s).", "Library →", () => Go(Pages.Library), false));
        }

        if (checks.Count == 0)
        {
            var okRow = Ui.HStack(9);
            okRow.Children.Add(Icons.Tinted(Icons.Check, 15, "GoodBrush"));
            okRow.Children.Add(Ui.Text("Ready to deploy.", null, true, 12.5));
            _healthContainer.Children.Add(Ui.Inset(okRow, new Thickness(13)));
        }
        else
        {
            foreach (var (text, actionLabel, action, isWarning) in checks)
            {
                var rowGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };
                var icon = Icons.Tinted(isWarning ? Icons.Warning : Icons.Import, 14,
                    isWarning ? "WarnBrush" : "AccentBrush");
                icon.Margin = new Thickness(0, 2, 10, 0);
                rowGrid.Children.Add(icon);

                var msg = Ui.Muted(text, true, 12.5);
                msg.VerticalAlignment = VerticalAlignment.Center;
                Grid.SetColumn(msg, 1);
                rowGrid.Children.Add(msg);

                if (actionLabel is not null && action is not null)
                {
                    var btn = Ui.Btn(actionLabel, action, "link");
                    btn.Margin = new Thickness(10, 0, 0, 0);
                    btn.VerticalAlignment = VerticalAlignment.Center;
                    Grid.SetColumn(btn, 2);
                    rowGrid.Children.Add(btn);
                }

                _healthContainer.Children.Add(Ui.Inset(rowGrid, new Thickness(13, 10)));
            }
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
