using System;
using System.Globalization;
using System.Linq;
using System.Collections.Generic;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using ViModManager.Core;
using ViModManager.Models;

namespace ViModManager.Views;

public partial class MainWindow
{
    private Control BuildOrderPage()
    {
        var root = Ui.VStack(18);

        var actions = new WrapPanel();
        actions.Children.Add(Spaced(Ui.BusyBtn("Deploy enabled", LoadAllAsync, "primary", null, Icons.Deploy)));
        actions.Children.Add(Spaced(Ui.BusyBtn("Unload all", UnloadAllAsync, "danger")));
        actions.Children.Add(Spaced(Ui.BusyBtn("Scan conflicts", ShowConflictsAsync, "ghost", null, Icons.Warning)));
        root.Children.Add(actions);

        var queueBody = Ui.VStack(12);
        queueBody.Children.Add(Ui.SectionHeader("Deployment queue"));
        _orderPanel = Ui.VStack(10);
        queueBody.Children.Add(_orderPanel);
        root.Children.Add(Ui.Panel(queueBody, "panel"));

        var conflictsBody = Ui.VStack(12);
        conflictsBody.Children.Add(Ui.SectionHeader("Destination conflicts"));
        _conflictPanel = Ui.VStack(8);
        conflictsBody.Children.Add(Ui.Inset(_conflictPanel, new Thickness(16)));
        root.Children.Add(Ui.Panel(conflictsBody, "panel-soft"));

        return PageScroller(root);
    }

    private void RefreshOrder()
    {
        Ui.Clear(_orderPanel);
        var mods = _viewModel.Mods;
        if (mods.Count == 0)
        {
            _orderPanel.Children.Add(Ui.Muted("No packages yet.", true));
        }

        for (int position = 0; position < mods.Count; position++)
        {
            var mod = mods[position];
            var rowGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,Auto") };

            var indexBadge = Ui.Badge((position + 1).ToString("00", CultureInfo.InvariantCulture), mod.Enabled ? "accent" : null);
            indexBadge.Margin = new Thickness(0, 0, 14, 0);
            rowGrid.Children.Add(indexBadge);

            var info = Ui.VStack(3);
            info.VerticalAlignment = VerticalAlignment.Center;
            var title = Ui.HStack(8);
            title.Children.Add(Ui.Text(mod.Name, null, true, 14, FontWeight.SemiBold));
            if (mod.Installed)
            {
                title.Children.Add(Ui.Badge("Deployed", "good"));
            }

            if (!mod.Enabled)
            {
                title.Children.Add(Ui.Badge("Skipped", "warn"));
            }

            info.Children.Add(title);
            info.Children.Add(Ui.Muted($"{mod.Kind} · {_viewModel.DeployableSummary(mod)}", false, 11.5));
            Grid.SetColumn(info, 1);
            rowGrid.Children.Add(info);

            var enabled = new ToggleSwitch
            {
                IsChecked = mod.Enabled,
                OnContent = "Include",
                OffContent = "Hold",
                Margin = new Thickness(14, 0),
                VerticalAlignment = VerticalAlignment.Center,
            };
            enabled.Click += (_, _) => ToggleSelected(mod);
            Grid.SetColumn(enabled, 2);
            rowGrid.Children.Add(enabled);

            var actions = Ui.HStack(6);
            actions.VerticalAlignment = VerticalAlignment.Center;
            var first = Ui.Btn("Top", () => MoveModTo(mod.Id, 0), "ghost chip", "Move to top");
            first.IsEnabled = position > 0;
            var up = Ui.IconBtn("▲", () => MoveMod(mod.Id, -1), "Move up");
            up.IsEnabled = position > 0;
            var down = Ui.IconBtn("▼", () => MoveMod(mod.Id, 1), "Move down");
            down.IsEnabled = position < mods.Count - 1;
            var open = Ui.Btn("Open", () => SelectMod(mod.Id), "soft chip", "Open in Library");
            actions.Children.Add(first);
            actions.Children.Add(up);
            actions.Children.Add(down);
            actions.Children.Add(open);
            Grid.SetColumn(actions, 3);
            rowGrid.Children.Add(actions);

            _orderPanel.Children.Add(Ui.Panel(rowGrid, "tight"));
        }

        RefreshConflicts();
    }

    private void RefreshConflicts()
    {
        Ui.Clear(_conflictPanel);
        var nodes = _viewModel.ConflictTree();
        var patchNodes = _viewModel.PatchConflicts();
        if (nodes.Count == 0 && patchNodes.Count == 0)
        {
            _conflictPanel.Children.Add(Ui.Muted("No overlaps."));
            return;
        }

        foreach (var node in nodes.Take(25))
        {
            var row = Ui.HStack(10);
            row.Children.Add(Ui.Badge(node.IsOverridden ? "Pinned" : "Overlap",
                node.IsOverridden ? "accent" : "warn"));
            row.Children.Add(Ui.Mono($"{node.Destination}  →  {node.WinnerName}", true));
            _conflictPanel.Children.Add(row);

            var choices = new WrapPanel { Margin = new Thickness(22, 0, 0, 0) };
            foreach (var claimant in node.Claimants)
            {
                bool winner = claimant.Id == node.WinnerId;
                string destination = node.Destination;
                string id = claimant.Id;
                choices.Children.Add(Spaced(Ui.Btn(
                    winner ? $"Winner: {claimant.Name}" : $"Use {claimant.Name}",
                    () =>
                    {
                        _viewModel.SetFileOverride(destination, id);
                        RefreshConflicts();
                    },
                    winner ? "soft chip" : "ghost chip")));
            }

            if (node.IsOverridden)
            {
                string destination = node.Destination;
                choices.Children.Add(Spaced(Ui.Btn("Automatic", () =>
                {
                    _viewModel.ClearFileOverride(destination);
                    RefreshConflicts();
                }, "ghost chip")));
            }

            choices.Children.Add(Spaced(Ui.Btn("Explain",
                () => _ = ShowConflictExplanationAsync(node), "ghost chip",
                "Show who writes which keys and where they disagree")));
            _conflictPanel.Children.Add(choices);
        }

        if (nodes.Count > 25)
        {
            _conflictPanel.Children.Add(Ui.Muted($"+{nodes.Count - 25} more overlaps.", true, 11));
        }

        if (patchNodes.Count > 0)
        {
            _conflictPanel.Children.Add(Ui.Muted(
                "Patched files (no shared file, but both packages set keys):", true, 11));
        }

        foreach (var patchNode in patchNodes.Take(15))
        {
            var row = Ui.HStack(10);
            row.Children.Add(Ui.Badge("Patch", "warn"));
            row.Children.Add(Ui.Mono($"{patchNode.Destination}  →  {patchNode.WinnerName}", true));
            row.Children.Add(Ui.Btn("Explain",
                () => _ = ShowPatchExplanationAsync(patchNode), "ghost chip",
                "Show which keys clash"));
            _conflictPanel.Children.Add(row);
        }

        if (patchNodes.Count > 15)
        {
            _conflictPanel.Children.Add(Ui.Muted($"+{patchNodes.Count - 15} more patched file(s).", true, 11));
        }
    }

    private async Task ShowConflictExplanationAsync(ConflictNode node)
    {
        try
        {
            ConflictExplanation explanation = await Task.Run(() => _viewModel.ExplainConflict(node));
            await Dialogs.Info(this, "Conflict explanation", FormatExplanation(explanation));
        }
        catch (Exception exception)
        {
            await Dialogs.Info(this, "Conflict", exception.Message);
        }
    }

    private async Task ShowPatchExplanationAsync(PatchConflictNode node)
    {
        try
        {
            ConflictExplanation explanation = await Task.Run(() => _viewModel.ExplainPatchConflict(node));
            await Dialogs.Info(this, "Patch conflict explanation", FormatExplanation(explanation));
        }
        catch (Exception exception)
        {
            await Dialogs.Info(this, "Conflict", exception.Message);
        }
    }

    private static string FormatExplanation(ConflictExplanation explanation)
    {
        var lines = new List<string>
        {
            explanation.Destination + "  ->  " + explanation.Winner,
        };
        lines.AddRange(explanation.Claimants.Select(claimant => "  " + claimant));
        if (explanation.KeyConflicts.Count == 0)
        {
            lines.Add("  No declared key is written with different values by two packages.");
        }
        else
        {
            lines.AddRange(explanation.KeyConflicts.Select(conflict => "  KEY CONFLICT  " + conflict));
        }

        return string.Join("\n", lines);
    }
}
