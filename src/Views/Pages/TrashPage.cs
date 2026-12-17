using System;
using System.Linq;
using System.Threading.Tasks;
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
    private StackPanel _trashList = null!;
    private TextBlock _trashPageSummary = null!;
    private TextBox _trashRetentionBox = null!;
    private TextBox _trashMaxBox = null!;
    private TextBlock _trashPolicyNote = null!;

    private Control BuildTrashPage()
    {
        var root = Ui.VStack(14);

        var (card, body) = SectionCard("Recycle bin", "Local only · the one place for bin actions");
        _trashPageSummary = Ui.Muted("Checking…", true, 11.5);
        body.Children.Add(_trashPageSummary);

        var actions = new WrapPanel();
        actions.Children.Add(Spaced(Ui.Btn("Refresh", RefreshTrashPage, "ghost chip")));
        actions.Children.Add(Spaced(Ui.Btn("Open folder",
            () => OpenFolderInExplorer(_services.Manager.Trash.TrashDir), "ghost chip",
            "Open the private recycle-bin folder")));
        actions.Children.Add(Spaced(Ui.BusyBtn("Prune now", PruneTrashAsync, "soft chip",
            "Apply the saved day and item limits right now")));
        actions.Children.Add(Spaced(Ui.BusyBtn("Empty bin", EmptyTrashAsync, "danger chip",
            "Permanently delete every item in the bin")));
        body.Children.Add(actions);

        body.Children.Add(Ui.Muted(
            "Removed mods, cleared logs, and repair snapshots are moved here. Restore puts an item back where it was.",
            true, 10.5));

        _trashList = Ui.VStack(6);
        body.Children.Add(_trashList);
        root.Children.Add(card);

        var (policyCard, policyBody) = SectionCard("Retention",
            "Applied at startup and when you press Prune now");
        policyBody.Children.Add(Ui.Muted(
            "Items older than the day limit or beyond the item cap are removed permanently. 0 means no limit.",
            true, 11));
        _trashRetentionBox = new TextBox
        {
            Text = Settings.TrashRetentionDays.ToString(),
            Width = 96,
            Watermark = "days",
        };
        AutomationProperties.SetName(_trashRetentionBox, "Keep recycle-bin items for days");
        _trashMaxBox = new TextBox
        {
            Text = Settings.TrashMaxItems.ToString(),
            Width = 96,
            Watermark = "items",
        };
        AutomationProperties.SetName(_trashMaxBox, "Maximum recycle-bin items");
        var policyRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto,Auto") };
        var daysRow = Ui.HStack(8);
        daysRow.Children.Add(Ui.Muted("Days", false, 11.5));
        daysRow.Children.Add(_trashRetentionBox);
        policyRow.Children.Add(daysRow);
        var itemsRow = Ui.HStack(8);
        itemsRow.Children.Add(Ui.Muted("Items", false, 11.5));
        itemsRow.Children.Add(_trashMaxBox);
        itemsRow.Margin = new Thickness(12, 0, 0, 0);
        Grid.SetColumn(itemsRow, 1);
        policyRow.Children.Add(itemsRow);
        var save = Ui.Btn("Save limits", SaveTrashPolicy, "primary chip");
        save.Margin = new Thickness(12, 0, 0, 0);
        Grid.SetColumn(save, 2);
        policyRow.Children.Add(save);
        policyBody.Children.Add(policyRow);
        _trashPolicyNote = Ui.Muted("", true, 10.5);
        policyBody.Children.Add(_trashPolicyNote);
        root.Children.Add(policyCard);

        return PageScroller(root);
    }

    private void RefreshTrashPage()
    {
        if (_trashList is null)
        {
            return;
        }

        if (_trashRetentionBox is not null && !_trashRetentionBox.IsFocused)
        {
            _trashRetentionBox.Text = Settings.TrashRetentionDays.ToString();
        }

        if (_trashMaxBox is not null && !_trashMaxBox.IsFocused)
        {
            _trashMaxBox.Text = Settings.TrashMaxItems.ToString();
        }

        var entries = _viewModel.Trash();
        long bytes = entries.Sum(entry => entry.Bytes);
        _trashPageSummary.Text = entries.Count == 0
            ? "The bin is empty."
            : $"{entries.Count} item(s) · {PackageFetcher.FormatBytes(bytes)}";

        Ui.Clear(_trashList);
        if (entries.Count == 0)
        {
            _trashList.Children.Add(Ui.Muted("Nothing has been deleted recently.", true, 12));
            return;
        }

        foreach (TrashEntry entry in entries)
        {
            var info = Ui.VStack(2);
            info.Children.Add(Ui.Text(entry.Label, null, true, 12.5, FontWeight.SemiBold));

            string meta = $"{entry.Kind} · {entry.Time} · {PackageFetcher.FormatBytes(entry.Bytes)}";
            if (!string.IsNullOrWhiteSpace(entry.Detail))
            {
                meta += " · " + entry.Detail;
            }

            info.Children.Add(Ui.Muted(meta, true, 10.5));
            info.Children.Add(Ui.Mono(entry.OriginalPath, true));

            TrashEntry captured = entry;
            var buttons = Ui.HStack(6);
            buttons.VerticalAlignment = VerticalAlignment.Center;
            buttons.Children.Add(Ui.BusyBtn("Restore", () => RestoreTrashAsync(captured), "chip",
                "Move this item back to its original path"));
            buttons.Children.Add(Ui.BusyBtn("Delete", () => DeleteTrashAsync(captured), "danger chip",
                "Permanently delete this item"));

            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
            row.Children.Add(info);
            Grid.SetColumn(buttons, 1);
            row.Children.Add(buttons);

            _trashList.Children.Add(Ui.Inset(row, new Thickness(12, 9)));
        }
    }

    private void SaveTrashPolicy()
    {
        if (!int.TryParse(_trashRetentionBox.Text, out int days)
            || !int.TryParse(_trashMaxBox.Text, out int items))
        {
            _trashPolicyNote.Text = "Enter whole numbers for days and items.";
            return;
        }

        var settings = _services.Settings.Current;
        settings.TrashRetentionDays = Math.Clamp(days, 0, 3650);
        settings.TrashMaxItems = Math.Clamp(items, 0, 10000);
        _services.Settings.Save();
        _trashRetentionBox.Text = settings.TrashRetentionDays.ToString();
        _trashMaxBox.Text = settings.TrashMaxItems.ToString();
        _trashPolicyNote.Text = "Saved. Nothing is pruned until you press Prune now or restart.";
        Notify("Recycle-bin limits saved.", "good");
    }

    private async Task PruneTrashAsync()
    {
        int before = _viewModel.Trash().Count;
        BeginBusy("Pruning the recycle bin…");
        try
        {
            await Task.Run(() =>
                _services.Manager.PruneTrash(Settings.TrashRetentionDays, Settings.TrashMaxItems));
            RefreshAll();
            int removed = before - _viewModel.Trash().Count;
            Notify($"Pruned {removed} item(s) from the recycle bin.", "good");
        }
        catch (Exception exception)
        {
            await Dialogs.Info(this, "Could not prune the recycle bin", exception.Message);
        }
        finally
        {
            EndBusy();
        }
    }

    private async Task RestoreTrashAsync(TrashEntry entry)
    {
        if (!await Dialogs.Confirm(
                this,
                "Restore item",
                $"Restore \u201c{entry.Label}\u201d to:\n{entry.OriginalPath}?",
                "Restore"))
        {
            return;
        }

        BeginBusy("Restoring…");
        try
        {
            await Task.Run(() => _viewModel.RestoreTrash(entry));
            RefreshAll();
            Notify($"{entry.Label} restored.", "good");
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

    private async Task DeleteTrashAsync(TrashEntry entry)
    {
        if (!await Dialogs.Confirm(
                this,
                "Delete permanently",
                $"Permanently delete \u201c{entry.Label}\u201d?\n\nThis cannot be undone.",
                "Delete",
                danger: true))
        {
            return;
        }

        BeginBusy("Deleting…");
        try
        {
            await Task.Run(() => _viewModel.DeleteTrash(entry));
            RefreshAll();
        }
        catch (Exception exception)
        {
            await Dialogs.Info(this, "Delete failed", exception.Message);
        }
        finally
        {
            EndBusy();
        }
    }
}
