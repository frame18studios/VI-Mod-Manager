using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Automation;
using ViModManager.Models;

namespace ViModManager.Views;

public partial class MainWindow
{
    private ComboBox? _historyRestorePicker;
    private Button? _undoButton;
    private List<HistoryEntry> _historyRestorable = new();

    private Control BuildHistoryPage()
    {
        var root = Ui.VStack(18);

        var body = Ui.VStack(12);
        body.Children.Add(Ui.SectionHeader("Activity log"));

        var controls = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto") };
        _historySearch = Ui.Search("Filter by action, mod name, or detail…", _ => RefreshHistory());
        controls.Children.Add(_historySearch);

        var copy = Ui.Btn("Copy", () =>
        {
            if (TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard && _historyBox is not null)
            {
                _ = clipboard.SetTextAsync(_historyBox.Text ?? "");
            }
        }, "ghost chip", "Copy the filtered log to the clipboard");
        copy.Margin = new Thickness(10, 0, 0, 0);
        Grid.SetColumn(copy, 1);
        controls.Children.Add(copy);

        var clear = Ui.BusyBtn("Clear log", ClearHistoryAsync, "danger chip");
        clear.Margin = new Thickness(10, 0, 0, 0);
        Grid.SetColumn(clear, 2);
        controls.Children.Add(clear);

        body.Children.Add(controls);

        // One-step undo for the last reversible action (deploy, unload, replace, repair, dedupe, clear log, remove).
        var undoRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        var undo = Ui.BusyBtn("Undo last action", UndoLastAsync, "chip", UndoTooltip());
        undoRow.Children.Add(undo);
        _undoButton = undo;
        body.Children.Add(undoRow);

        var restoreRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        _historyRestorePicker = new ComboBox
        {
            PlaceholderText = "Restorable entries",
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch,
        };
        AutomationProperties.SetName(_historyRestorePicker, "Restorable history entry");
        AutomationProperties.SetHelpText(_historyRestorePicker,
            "Choose a prior deployment to restore, then press Restore.");
        restoreRow.Children.Add(_historyRestorePicker);

        var restore = Ui.BusyBtn("Restore", RestoreHistoryAsync, "chip");
        restore.Margin = new Thickness(10, 0, 0, 0);
        Grid.SetColumn(restore, 1);
        restoreRow.Children.Add(restore);
        body.Children.Add(restoreRow);

        body.Children.Add(Ui.AccentRule(4, 6));
        _historyBox = Ui.Readout("No activity matches this filter.", 500);
        body.Children.Add(_historyBox);
        root.Children.Add(Ui.Panel(body, "panel"));

        return PageScroller(root);
    }

    private void RefreshHistory()
    {
        string query = _historySearch.Text?.Trim().ToLowerInvariant() ?? "";
        var entries = _services.History.Current.Entries.Where(entry =>
            query.Length == 0 || $"{entry.Time} {entry.Action} {entry.Mod} {entry.Detail}"
                .ToLowerInvariant().Contains(query, StringComparison.Ordinal));

        _historyBox.Text = entries.Any()
            ? string.Join(Environment.NewLine, entries.Select(entry =>
                $"{entry.Time}   {entry.Action,-22} {entry.Mod,-28} {entry.Detail}"))
            : "No activity matches this filter.";

        _historyRestorable = entries.Where(entry => entry.CanRestore).Take(50).ToList();
        UpdateUndoButton();
        if (_historyRestorePicker is null)
        {
            return;
        }

        int selected = _historyRestorePicker.SelectedIndex;
        _historyRestorePicker.ItemsSource = _historyRestorable
            .Select(entry => $"{entry.Time} · {entry.Action} · {entry.Mod}")
            .ToList();
        _historyRestorePicker.SelectedIndex =
            selected >= 0 && selected < _historyRestorable.Count ? selected : -1;
    }

    private string UndoTooltip()
    {
        string? label = _viewModel.UndoLabel;
        return label is null
            ? "Nothing to undo"
            : $"Reverse the last action: {label}";
    }

    private async Task UndoLastAsync()
    {
        if (_viewModel.UndoLabel is null)
        {
            await Dialogs.Info(this, "Nothing to undo", "There is no reversible action to undo.");
            return;
        }

        bool confirmed = await Dialogs.Confirm(
            this,
            "Undo last action",
            $"Reverse the last action?\n\n{_viewModel.UndoLabel}",
            confirmText: "Undo");
        if (!confirmed)
        {
            return;
        }

        BeginBusy("Undoing…");
        try
        {
            ViModManager.Core.UndoOutcome outcome = await Task.Run(() => _viewModel.UndoLast());
            RefreshAll();
            RefreshHistory();
            await Dialogs.Info(this, outcome.Success ? "Undone" : "Undo failed", outcome.Message);
            if (outcome.Success)
            {
                Notify("Last action undone.", "good");
            }
        }
        catch (Exception exception)
        {
            await Dialogs.Info(this, "Undo failed", exception.Message);
        }
        finally
        {
            EndBusy();
            UpdateUndoButton();
        }
    }

    private void UpdateUndoButton()
    {
        if (_undoButton is null)
        {
            return;
        }

        _undoButton.IsEnabled = _viewModel.UndoLabel is not null;
        ToolTip.SetTip(_undoButton, UndoTooltip());
    }

    private async Task RestoreHistoryAsync()
    {
        int index = _historyRestorePicker?.SelectedIndex ?? -1;
        if (index < 0 || index >= _historyRestorable.Count)
        {
            await Dialogs.Info(this, "Choose an entry", "Select a restorable entry first.");
            return;
        }

        HistoryEntry entry = _historyRestorable[index];
        string? targetDir = await TargetDirOrWarnAsync();
        if (targetDir is null)
        {
            return;
        }

        if (!await Dialogs.Confirm(
                this,
                "Restore deployment",
                $"Return {entry.Mod} to its deployment before \"{entry.Action}\"?",
                confirmText: "Restore"))
        {
            return;
        }

        BeginBusy("Restoring previous deployment…");
        try
        {
            await _services.Manager.RestoreHistoryAsync(entry, targetDir);
            RefreshAll();
            RefreshHistory();
            await Dialogs.Info(
                this,
                "Deployment restored",
                $"{entry.Mod} is back at its earlier deployment.");
        }
        catch (Exception exception)
        {
            await Dialogs.Info(this, "Restore failed", exception.Message);
        }
        finally
        {
            EndBusy();
        }
    }
}
