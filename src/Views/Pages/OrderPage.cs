using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using ViModManager.Core;
using ViModManager.Models;

namespace ViModManager.Views;

public partial class MainWindow
{
    private static readonly DataFormat<string> OrderDragFormat =
        DataFormat.CreateStringApplicationFormat("vimm-load-order");

    private string? _orderDragId;
    private readonly Dictionary<string, Border> _orderRows = new(StringComparer.Ordinal);

    private Control BuildOrderPage()
    {
        var root = Ui.VStack(18);

        var actions = new WrapPanel();
        actions.Children.Add(Spaced(Ui.BusyBtn("Deploy enabled", LoadAllAsync, "primary", null, Icons.Deploy)));
        actions.Children.Add(Spaced(Ui.BusyBtn("Unload all", UnloadAllAsync, "danger")));
        root.Children.Add(actions);

        var queueBody = Ui.VStack(12);
        queueBody.Children.Add(Ui.SectionHeader("Deployment queue",
            "Drag the handle, or focus a row and press Ctrl+Up / Ctrl+Down."));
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
        _orderRows.Clear();
        var mods = _viewModel.Mods;
        if (mods.Count == 0)
        {
            _orderPanel.Children.Add(Ui.Muted("No mods yet.", true));
        }

        for (int position = 0; position < mods.Count; position++)
        {
            var mod = mods[position];
            int index = position;
            var topRow = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,Auto,*,Auto") };

            var handle = new TextBlock
            {
                Text = "⠿",
                Cursor = new Cursor(StandardCursorType.SizeAll),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 12, 0),
                Opacity = 0.7,
            };
            AutomationProperties.SetName(handle, $"Drag {mod.Name} to reorder");
            AutomationProperties.SetHelpText(handle, "Drag onto another row to move this mod there.");
            handle.PointerPressed += async (_, args) =>
            {
                if (!args.GetCurrentPoint(handle).Properties.IsLeftButtonPressed)
                {
                    return;
                }

                var transfer = new DataTransfer();
                transfer.Add(DataTransferItem.Create(OrderDragFormat, mod.Id));
                _orderDragId = mod.Id;
                try
                {
                    await DragDrop.DoDragDropAsync(args, transfer, DragDropEffects.Move);
                }
                finally
                {
                    _orderDragId = null;
                }
            };
            topRow.Children.Add(handle);

            var indexBadge = Ui.Badge((index + 1).ToString("00", CultureInfo.InvariantCulture),
                mod.Enabled ? "accent" : null);
            indexBadge.Margin = new Thickness(0, 0, 14, 0);
            Grid.SetColumn(indexBadge, 1);
            topRow.Children.Add(indexBadge);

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
                title.Children.Add(Ui.Badge("Held", "warn"));
            }

            info.Children.Add(title);
            info.Children.Add(Ui.Muted($"{mod.Kind} · {_viewModel.DeployableSummary(mod)}", false, 11.5));
            Grid.SetColumn(info, 2);
            topRow.Children.Add(info);

            ToggleSwitch enabled = Ui.Toggle(
                $"Include {mod.Name} in deployment",
                mod.Enabled,
                value => SetModEnabled(mod, value),
                "Included mods deploy; held mods stay in the library.",
                "Include",
                "Hold");
            enabled.Margin = new Thickness(14, 0);
            enabled.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(enabled, 3);
            topRow.Children.Add(enabled);

            var rowActions = new WrapPanel
            {
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 6, 0, 0),
            };
            var first = Ui.IconBtn("⇤", () => MoveModToAndFocus(mod.Id, 0), "Move to top");
            first.IsEnabled = index > 0;
            var up = Ui.IconBtn("▲", () => MoveModAndFocus(mod.Id, -1), "Move up");
            up.IsEnabled = index > 0;
            var down = Ui.IconBtn("▼", () => MoveModAndFocus(mod.Id, 1), "Move down");
            down.IsEnabled = index < mods.Count - 1;
            var open = Ui.Btn("Open", () => SelectMod(mod.Id), "soft chip", "Open in Library");
            rowActions.Children.Add(Spaced(first));
            rowActions.Children.Add(Spaced(up));
            rowActions.Children.Add(Spaced(down));
            rowActions.Children.Add(Spaced(open));

            var rowBody = Ui.VStack(0);
            rowBody.Children.Add(topRow);
            rowBody.Children.Add(rowActions);
            Border rowPanel = Ui.Panel(rowBody, "tight");
            rowPanel.Focusable = true;
            AutomationProperties.SetName(rowPanel,
                $"{index + 1}. {mod.Name}. {(mod.Enabled ? "Included" : "Held")}. "
                + (mod.Installed ? "Deployed." : "Not deployed."));
            AutomationProperties.SetHelpText(rowPanel,
                "Ctrl+Up and Ctrl+Down reorder. Enter opens it in the Library. Drag the handle to move it.");
            rowPanel.KeyDown += (_, args) =>
            {
                bool control = args.KeyModifiers.HasFlag(KeyModifiers.Control);
                if (control && args.Key == Key.Up)
                {
                    args.Handled = true;
                    MoveModAndFocus(mod.Id, -1);
                }
                else if (control && args.Key == Key.Down)
                {
                    args.Handled = true;
                    MoveModAndFocus(mod.Id, 1);
                }
                else if (args.Key == Key.Enter)
                {
                    args.Handled = true;
                    SelectMod(mod.Id);
                }
            };

            DragDrop.SetAllowDrop(rowPanel, true);
            DragDrop.AddDragOverHandler(rowPanel, (_, args) =>
            {
                args.DragEffects = _orderDragId is null ? DragDropEffects.None : DragDropEffects.Move;
                rowPanel.Classes.Set("drop-target", _orderDragId is not null && _orderDragId != mod.Id);
            });
            DragDrop.AddDragLeaveHandler(rowPanel, (_, _) =>
                rowPanel.Classes.Set("drop-target", false));
            DragDrop.AddDropHandler(rowPanel, (_, args) =>
            {
                rowPanel.Classes.Set("drop-target", false);
                args.Handled = true;
                if (_orderDragId is not { } draggedId || draggedId == mod.Id)
                {
                    _orderDragId = null;
                    return;
                }

                ModRecord? dragged = _viewModel.Get(draggedId);
                _orderDragId = null;
                if (dragged is not null)
                {
                    _viewModel.MoveTo(dragged, index);
                    RefreshOrder();
                    RefreshLibrary();
                }
            });

            _orderRows[mod.Id] = rowPanel;
            _orderPanel.Children.Add(rowPanel);
        }

        RefreshConflicts();
    }

    private void MoveModAndFocus(string modId, int delta)
    {
        MoveMod(modId, delta);
        Dispatcher.UIThread.Post(() =>
        {
            if (_orderRows.TryGetValue(modId, out Border? row))
            {
                row.Focus();
            }
        }, DispatcherPriority.Input);
    }

    private void MoveModToAndFocus(string modId, int target)
    {
        MoveModTo(modId, target);
        Dispatcher.UIThread.Post(() =>
        {
            if (_orderRows.TryGetValue(modId, out Border? row))
            {
                row.Focus();
            }
        }, DispatcherPriority.Input);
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

            var explanation = Ui.Muted("", true, 10.5);
            explanation.IsVisible = false;
            choices.Children.Add(Spaced(Ui.Btn("Explain",
                () => Ui.RunGuarded(this, "Conflict explanation", async () =>
                {
                    string text = FormatExplanation(await Task.Run(() => _viewModel.ExplainConflict(node)));
                    explanation.Text = text;
                    explanation.IsVisible = !explanation.IsVisible;
                }),
                "ghost chip",
                "Show who writes which keys and where they disagree")));
            _conflictPanel.Children.Add(choices);
            _conflictPanel.Children.Add(explanation);
        }

        if (nodes.Count > 25)
        {
            _conflictPanel.Children.Add(Ui.Muted($"+{nodes.Count - 25} more overlaps.", true, 11));
        }

        if (patchNodes.Count > 0)
        {
            _conflictPanel.Children.Add(Ui.Muted(
                "Patched files (no shared file, but both mods set keys):", true, 11));
        }

        foreach (var patchNode in patchNodes.Take(15))
        {
            var row = Ui.HStack(10);
            row.Children.Add(Ui.Badge("Patch", "warn"));
            row.Children.Add(Ui.Mono($"{patchNode.Destination}  →  {patchNode.WinnerName}", true));
            var explanation = Ui.Muted("", true, 10.5);
            explanation.IsVisible = false;
            row.Children.Add(Ui.Btn("Explain",
                () => Ui.RunGuarded(this, "Patch conflict explanation", async () =>
                {
                    string text = FormatExplanation(await Task.Run(() => _viewModel.ExplainPatchConflict(patchNode)));
                    explanation.Text = text;
                    explanation.IsVisible = !explanation.IsVisible;
                }),
                "ghost chip",
                "Show which keys clash"));
            _conflictPanel.Children.Add(row);
            _conflictPanel.Children.Add(explanation);
        }

        if (patchNodes.Count > 15)
        {
            _conflictPanel.Children.Add(Ui.Muted($"+{patchNodes.Count - 15} more patched file(s).", true, 11));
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
            lines.Add("  No declared key is written with different values by two mods.");
        }
        else
        {
            lines.AddRange(explanation.KeyConflicts.Select(conflict => "  KEY CONFLICT  " + conflict));
        }

        return string.Join("\n", lines);
    }
}
