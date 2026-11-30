using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using ViModManager.Models;

namespace ViModManager.Views;

public partial class MainWindow
{
    private ComboBox? _historyRestorePicker;
    private List<HistoryEntry> _historyRestorable = new();

    private Control BuildHistoryPage()
    {
        var root = Ui.VStack(18);

        var body = Ui.VStack(12);
        body.Children.Add(Ui.SectionHeader("Activity log"));

        var controls = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        _historySearch = Ui.Search("Filter by action, package name, or detail…", _ => RefreshHistory());
        controls.Children.Add(_historySearch);

        var clear = Ui.BusyBtn("Clear log", ClearHistoryAsync, "danger chip");
        clear.Margin = new Thickness(10, 0, 0, 0);
        Grid.SetColumn(clear, 1);
        controls.Children.Add(clear);

        body.Children.Add(controls);

        var restoreRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        _historyRestorePicker = new ComboBox
        {
            PlaceholderText = "Restorable entries",
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch,
        };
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
