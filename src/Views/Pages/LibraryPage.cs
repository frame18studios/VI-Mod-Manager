using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using ViModManager.Core;
using ViModManager.Models;

namespace ViModManager.Views;

public partial class MainWindow
{
    private const string SortByOrder = "Load order";
    private string _sortOrder = SortByOrder;
    private HashSet<string> _buildMismatchNames = new(StringComparer.OrdinalIgnoreCase);

    private static readonly string[] DetailTabNames =
    {
        "Overview", "Configure", "Files", "Variants", "Dependencies", "Activity",
    };

    private TabStrip _detailTabs = null!;
    private ContentControl _detailHost = null!;
    private readonly Dictionary<int, Control> _detailCache = new();
    private Dictionary<string, string> _detailValues = new(StringComparer.Ordinal);
    private string? _detailConfigTarget;
    private string? _detailModId;
    private int _detailTab;
    private bool _configDirty;
    private Border? _configDirtyBadge;
    private bool _showAllFiles;
    private readonly HashSet<string> _bulkSelected = new(StringComparer.Ordinal);
    private WrapPanel _bulkBar = null!;
    private TextBlock _bulkCount = null!;
    private HashSet<string> _possibleUpdates = new(StringComparer.OrdinalIgnoreCase);
    private Button _updatesButton = null!;
    private bool _syncingModSelection;
    private TextBlock _libraryEmpty = null!;

    private Control BuildLibraryPage()
    {
        double listWidth = Math.Clamp(Settings.LibraryListWidth,
            AppSettings.MinLibraryListWidth, AppSettings.MaxLibraryListWidth);
        var grid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions(
                $"{listWidth.ToString(CultureInfo.InvariantCulture)},6,*"),
        };

        var leftGrid = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,Auto,Auto,*") };
        var headerRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto") };
        headerRow.Children.Add(Ui.H2("Mods"));
        _libraryCount = Ui.Kicker("0 mods");
        _libraryCount.HorizontalAlignment = HorizontalAlignment.Right;
        _libraryCount.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(_libraryCount, 1);
        headerRow.Children.Add(_libraryCount);
        _updatesButton = Ui.BusyBtn("Updates", CheckUpdatesAsync, "ghost chip",
            "Check saved source links for all mods (explicit; reads HTTPS headers only)");
        _updatesButton.Margin = new Thickness(10, 0, 0, 0);
        _updatesButton.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(_updatesButton, 2);
        headerRow.Children.Add(_updatesButton);
        leftGrid.Children.Add(headerRow);

        _kindFilter = Settings.LibraryKindFilter;
        _statusFilterValue = Settings.LibraryStatusFilter;
        _sortOrder = Settings.LibrarySort;

        _search = Ui.Search("Filter by name, author or type…", value =>
        {
            Settings.LibrarySearch = value;
            RefreshLibrary();
        });
        _search.Margin = new Thickness(0, 12, 0, 0);
        Grid.SetRow(_search, 1);
        leftGrid.Children.Add(_search);

        var filters = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,*,*"),
            Margin = new Thickness(0, 10, 0, 0),
        };
        _typeFilter = Ui.Drop(ModClassifier.AllKinds, _kindFilter, value =>
        {
            _kindFilter = value;
            Settings.LibraryKindFilter = value;
            _services.Settings.Save();
            RefreshLibrary();
        }, "Filter by kind");
        _statusFilter = Ui.Drop(new[] { "All", "Enabled", "Disabled", "Deployed", "Not deployed" },
            _statusFilterValue, value =>
        {
            _statusFilterValue = value;
            Settings.LibraryStatusFilter = value;
            _services.Settings.Save();
            RefreshLibrary();
        }, "Filter by status");
        var sort = Ui.Drop(new[] { SortByOrder, "Name", "Size" }, _sortOrder, value =>
        {
            _sortOrder = value;
            Settings.LibrarySort = value;
            _services.Settings.Save();
            RefreshLibrary();
        }, "Sort the mod list");
        _typeFilter.Margin = new Thickness(0, 0, 4, 0);
        _statusFilter.Margin = new Thickness(4, 0, 4, 0);
        sort.Margin = new Thickness(4, 0, 0, 0);
        filters.Children.Add(_typeFilter);
        Grid.SetColumn(_statusFilter, 1);
        filters.Children.Add(_statusFilter);
        Grid.SetColumn(sort, 2);
        filters.Children.Add(sort);
        Grid.SetRow(filters, 2);
        leftGrid.Children.Add(filters);

        _bulkBar = new WrapPanel { Margin = new Thickness(0, 8, 0, 0), IsVisible = false };
        _bulkCount = Ui.Kicker("0 selected");
        _bulkCount.Margin = new Thickness(0, 0, 10, 0);
        _bulkCount.VerticalAlignment = VerticalAlignment.Center;
        _bulkBar.Children.Add(_bulkCount);
        _bulkBar.Children.Add(Spaced(Ui.Btn("Enable", () => BulkSetEnabled(true), "ghost chip")));
        _bulkBar.Children.Add(Spaced(Ui.Btn("Disable", () => BulkSetEnabled(false), "ghost chip")));
        _bulkBar.Children.Add(Spaced(Ui.BusyBtn("Deploy", BulkDeployAsync, "soft chip",
            "Deploy the selected enabled mods")));
        _bulkBar.Children.Add(Spaced(Ui.BusyBtn("Remove", BulkRemoveAsync, "danger chip",
            "Unload and move the selected mods to the recycle bin")));
        _bulkBar.Children.Add(Spaced(Ui.Btn("Clear", () =>
        {
            _bulkSelected.Clear();
            RefreshLibrary();
        }, "link")));
        Grid.SetRow(_bulkBar, 3);
        leftGrid.Children.Add(_bulkBar);

        _modList = new ListBox
        {
            ItemTemplate = new FuncDataTemplate<ModRecord>((mod, _) => BuildModCard(mod)),
            ItemsPanel = new FuncTemplate<Panel?>(() => new VirtualizingStackPanel()),
            SelectionMode = SelectionMode.Single,
            Margin = new Thickness(0, 12, 0, 10),
        };
        _modList.Classes.Add("mod-list");
        AutomationProperties.SetName(_modList, "Mod library");
        _modList.SelectionChanged += OnModListSelectionChanged;
        _modList.KeyDown += (_, args) =>
        {
            if (args.Key == Key.Space && _modList.SelectedItem is ModRecord mod)
            {
                args.Handled = true;
                SetModEnabled(mod, !mod.Enabled);
            }
        };

        _libraryEmpty = Ui.Muted("", true, 12);
        _libraryEmpty.HorizontalAlignment = HorizontalAlignment.Center;
        _libraryEmpty.VerticalAlignment = VerticalAlignment.Center;
        _libraryEmpty.Margin = new Thickness(16);
        _libraryEmpty.IsVisible = false;

        var listArea = new Grid();
        listArea.Children.Add(_modList);
        listArea.Children.Add(_libraryEmpty);
        Grid.SetRow(listArea, 4);
        leftGrid.Children.Add(listArea);

        var left = Ui.Panel(leftGrid, "panel-soft", new Thickness(16));
        left.HorizontalAlignment = HorizontalAlignment.Stretch;
        Grid.SetColumn(left, 0);
        grid.Children.Add(left);

        var splitter = new GridSplitter
        {
            ResizeDirection = GridResizeDirection.Columns,
            ResizeBehavior = GridResizeBehavior.PreviousAndNext,
            Background = Brushes.Transparent,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            Cursor = new Cursor(StandardCursorType.SizeWestEast),
        };
        AutomationProperties.SetName(splitter, "Resize the mod list");
        AutomationProperties.SetHelpText(splitter,
            "Drag left or right, or use the arrow keys, to resize the list. The width is remembered.");
        Grid.SetColumn(splitter, 1);
        grid.Children.Add(splitter);
        splitter.DragCompleted += (_, _) =>
        {
            Settings.LibraryListWidth = Math.Clamp(
                left.Bounds.Width, AppSettings.MinLibraryListWidth, AppSettings.MaxLibraryListWidth);
            _services.Settings.Save();
        };

        _detailPanel = Ui.VStack(16);
        var right = new ScrollViewer
        {
            Content = _detailPanel,
            Margin = new Thickness(12, 0, 0, 0),
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Padding = new Thickness(0, 0, 6, 20),
        };
        Grid.SetColumn(right, 2);
        grid.Children.Add(right);

        // Restoring the saved query triggers one refresh now that every control exists.
        if (Settings.LibrarySearch.Length > 0)
        {
            _search.Text = Settings.LibrarySearch;
        }

        return grid;
    }

    private void RefreshLibrary()
    {
        var all = _viewModel.Mods;
        _bulkSelected.RemoveWhere(id => all.All(mod => mod.Id != id));
        RefreshBuildMismatches();
        string query = _search.Text?.Trim().ToLowerInvariant() ?? "";
        var filtered = all.Where(mod =>
        {
            if (_kindFilter != "All" && !string.Equals(mod.Kind, _kindFilter, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            return _statusFilterValue switch
            {
                "Enabled" => mod.Enabled,
                "Disabled" => !mod.Enabled,
                "Deployed" => mod.Installed,
                "Not deployed" => !mod.Installed,
                _ => true,
            };
        }).Where(mod => query.Length == 0 ||
            $"{mod.Name} {mod.Author} {mod.Description} {mod.Version} {mod.Kind}"
                .ToLowerInvariant().Contains(query, StringComparison.Ordinal)).ToList();

        filtered = _sortOrder switch
        {
            "Name" => filtered.OrderBy(mod => mod.Name, StringComparer.CurrentCultureIgnoreCase).ToList(),
            "Size" => filtered.OrderByDescending(ModSize).ToList(),
            _ => filtered,
        };

        // Keep the open detail while a form has unsaved edits; changing selection would discard them.
        if (!_configDirty && filtered.All(mod => mod.Id != _selectedModId))
        {
            _selectedModId = filtered.FirstOrDefault()?.Id;
        }

        var selected = filtered.FirstOrDefault(mod => mod.Id == _selectedModId);
        _syncingModSelection = true;
        try
        {
            if (filtered.Count == 0)
            {
                _modList.ItemsSource = null;
                _libraryEmpty.Text = all.Count == 0
                    ? "Library is empty. Import a mod or a single file."
                    : "No mods match the filters.";
                _libraryEmpty.IsVisible = true;
            }
            else
            {
                _libraryEmpty.IsVisible = false;
                _modList.ItemsSource = filtered;
                _modList.SelectedItem = selected;
                if (selected is not null)
                {
                    _modList.ScrollIntoView(selected);
                }
            }
        }
        finally
        {
            _syncingModSelection = false;
        }

        _libraryCount.Text = query.Length == 0 && _kindFilter == "All" && _statusFilterValue == "All"
            ? $"{all.Count} mod(s)"
            : $"{filtered.Count} / {all.Count}";
        if (_updatesButton is not null)
        {
            _updatesButton.Content = _possibleUpdates.Count > 0
                ? $"Updates ({_possibleUpdates.Count})"
                : "Updates";
        }

        UpdateBulkBar();
        if (!_configDirty)
        {
            RefreshDetail();
        }
    }

    private void OnModListSelectionChanged(object? sender, SelectionChangedEventArgs args)
    {
        if (_syncingModSelection || _modList.SelectedItem is not ModRecord mod)
        {
            return;
        }

        SelectMod(mod.Id);
    }

    /// <summary>Points the virtualized list at the selected mod without re-raising selection.</summary>
    private void SyncModSelection()
    {
        if (_modList is null)
        {
            return;
        }

        _syncingModSelection = true;
        try
        {
            _modList.SelectedItem = _modList.ItemsSource?.OfType<ModRecord>()
                .FirstOrDefault(mod => mod.Id == _selectedModId);
        }
        finally
        {
            _syncingModSelection = false;
        }
    }

    private async Task UpdatePossiblyUpdatedAsync()
    {
        var mods = _viewModel.Mods
            .Where(mod => _possibleUpdates.Contains(mod.Name))
            .ToList();
        if (mods.Count == 0)
        {
            return;
        }

        string? targetDir = null;
        if (mods.Any(mod => mod.Installed))
        {
            targetDir = await TargetDirOrWarnAsync();
            if (targetDir is null)
            {
                return;
            }
        }

        bool confirmed = await Dialogs.Confirm(this, "Update mods",
            $"Download and replace {mods.Count} mod(s)?\n\n"
            + "Each download is checked against its saved SHA-256 when present, and the old package is kept "
            + "for one-step undo. Nothing runs in the background; interrupted downloads resume from their .part file.",
            "Update");
        if (!confirmed)
        {
            return;
        }

        var updated = new List<string>();
        var errors = new List<string>();
        BeginBusy($"Updating {mods.Count} mod(s)…");
        _busyBar.IsIndeterminate = false;
        _busyBar.Value = 0;
        try
        {
            for (int index = 0; index < mods.Count; index++)
            {
                ModRecord mod = mods[index];
                int current = index;
                _busyText.Text = $"Updating {index + 1}/{mods.Count}: {mod.Name}…";
                var progress = new Progress<FetchProgress>(value =>
                {
                    if (value.Total is > 0)
                    {
                        double item = (double)value.Bytes / value.Total.Value;
                        _busyBar.Value = Math.Clamp((current + item) / mods.Count * 100, 0, 100);
                    }
                });
                try
                {
                    ModUpdateResult result = await _viewModel.UpdateModAsync(mod, targetDir, progress);
                    if (result.Updated is not null)
                    {
                        updated.Add(mod.Name);
                    }
                    else
                    {
                        errors.Add($"{mod.Name}: {result.Message}");
                    }
                }
                catch (Exception exception)
                {
                    errors.Add($"{mod.Name}: {exception.Message}");
                }
            }

            _busyBar.Value = 100;
        }
        finally
        {
            EndBusy();
        }

        _possibleUpdates.Clear();
        RefreshAll();
        Notify($"{updated.Count} mod(s) updated.", errors.Count == 0 ? "good" : "warn");
        if (errors.Count > 0)
        {
            await Dialogs.Info(this, "Updates finished with problems",
                string.Join("\n", errors.Take(8)));
        }
    }

    private void UpdateBulkBar()
    {
        if (_bulkBar is null)
        {
            return;
        }

        _bulkBar.IsVisible = _bulkSelected.Count > 0;
        if (_bulkCount is not null)
        {
            _bulkCount.Text = $"{_bulkSelected.Count} selected";
        }
    }

    private void BulkSetEnabled(bool enabled)
    {
        int changed = 0;
        foreach (string id in _bulkSelected.ToList())
        {
            ModRecord? mod = _viewModel.Get(id);
            if (mod is null || mod.Enabled == enabled)
            {
                continue;
            }

            _viewModel.Toggle(mod, enabled);
            changed++;
        }

        Notify($"{changed} mod(s) {(enabled ? "enabled" : "disabled")}.", "good");
        RefreshAll();
    }

    private async Task BulkDeployAsync()
    {
        string? targetDir = await TargetDirOrWarnAsync();
        if (targetDir is null)
        {
            return;
        }

        var mods = _bulkSelected
            .Select(id => _viewModel.Get(id))
            .OfType<ModRecord>()
            .Where(mod => mod.Enabled)
            .ToList();
        if (mods.Count == 0)
        {
            await Dialogs.Info(this, "Bulk deploy", "None of the selected mods are enabled.");
            return;
        }

        bool confirmed = await Dialogs.Confirm(this, "Deploy selected",
            $"Deploy {mods.Count} selected mod(s) into\n{targetDir}?", "Deploy");
        if (!confirmed)
        {
            return;
        }

        var errors = new List<string>();
        int deployed = 0;
        BeginBusy($"Deploying {mods.Count} mod(s)…");
        _busyBar.IsIndeterminate = false;
        _busyBar.Value = 0;
        try
        {
            for (int index = 0; index < mods.Count; index++)
            {
                ModRecord mod = mods[index];
                _busyText.Text = $"Deploying {index + 1}/{mods.Count}: {mod.Name}…";
                _busyBar.Value = index * 100.0 / mods.Count;
                try
                {
                    await _viewModel.DeployAsync(mod, targetDir);
                    deployed++;
                }
                catch (Exception exception)
                {
                    errors.Add($"{mod.Name}: {exception.Message}");
                }
            }
        }
        finally
        {
            EndBusy();
        }

        RefreshAll();
        Notify($"{deployed} mod(s) deployed.", errors.Count == 0 ? "good" : "warn");
        if (errors.Count > 0)
        {
            await Dialogs.Info(this, "Bulk deploy finished with problems",
                string.Join("\n", errors.Take(8)));
        }
    }

    private async Task BulkRemoveAsync()
    {
        var mods = _bulkSelected
            .Select(id => _viewModel.Get(id))
            .OfType<ModRecord>()
            .ToList();
        if (mods.Count == 0)
        {
            return;
        }

        bool needsTarget = mods.Any(mod => mod.Installed);
        string? targetDir = needsTarget ? await TargetDirOrWarnAsync() : null;
        if (needsTarget && targetDir is null)
        {
            return;
        }

        bool confirmed = await Dialogs.Confirm(this, "Remove selected mods",
            $"Remove {mods.Count} mod(s) from the library?\n\n"
            + "Deployed mods are unloaded first, and every package moves to the recycle bin.",
            "Remove", true);
        if (!confirmed)
        {
            return;
        }

        var errors = new List<string>();
        int removed = 0;
        BeginBusy($"Removing {mods.Count} mod(s)…");
        try
        {
            foreach (ModRecord mod in mods)
            {
                try
                {
                    if (mod.Installed && targetDir is not null)
                    {
                        await _viewModel.UnloadAsync(mod, targetDir);
                    }

                    _viewModel.Remove(mod);
                    removed++;
                }
                catch (Exception exception)
                {
                    errors.Add($"{mod.Name}: {exception.Message}");
                }
            }
        }
        finally
        {
            EndBusy();
        }

        _bulkSelected.Clear();
        RefreshAll();
        Notify($"{removed} mod(s) moved to the recycle bin.", errors.Count == 0 ? "good" : "warn");
        if (errors.Count > 0)
        {
            await Dialogs.Info(this, "Some mods were not removed",
                string.Join("\n", errors.Take(8)));
        }
    }

    private void RefreshBuildMismatches()
    {
        _buildMismatchNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            string gameFolder = GameFolder();
            if (gameFolder.Length == 0)
            {
                return;
            }

            foreach (ModGameCompatibility item in _viewModel.GameCompatibility(gameFolder))
            {
                if (item.State == "mismatch")
                {
                    _buildMismatchNames.Add(item.ModName);
                }
            }
        }
        catch (Exception exception)
        {
            AppLog.Warn("Build compatibility badges skipped: " + exception.Message);
        }
    }

    private Border BuildModCard(ModRecord mod)
    {
        var body = Ui.VStack(6);

        var titleRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        titleRow.Children.Add(Ui.Text(mod.Name, null, true, 14, FontWeight.SemiBold));
        var kindBadge = KindBadge(mod.Kind);
        kindBadge.Margin = new Thickness(8, 0, 0, 0);
        Grid.SetColumn(kindBadge, 1);
        titleRow.Children.Add(kindBadge);
        body.Children.Add(titleRow);

        var meta = new List<string>();
        if (!string.IsNullOrWhiteSpace(mod.Version) && mod.Version != "Unknown")
        {
            meta.Add("v" + mod.Version);
        }

        if (!string.IsNullOrWhiteSpace(mod.Author) && mod.Author != "Unknown")
        {
            meta.Add(mod.Author);
        }

        meta.Add(PackageFetcher.FormatBytes(ModSize(mod)));
        meta.Add(_viewModel.DeployableSummary(mod));
        body.Children.Add(Ui.Muted(string.Join(" · ", meta), true, 11.5));

        var badges = new WrapPanel();
        if (mod.Installed)
        {
            badges.Children.Add(Ui.Badge("Deployed", "good"));
        }

        if (!mod.Enabled)
        {
            badges.Children.Add(Ui.Badge("Disabled", "warn"));
        }

        if (mod.Requirements.Count > 0)
        {
            badges.Children.Add(Ui.Badge($"{mod.Requirements.Count} requirement(s)", "accent"));
        }

        if (mod.SourceUrl.Length > 0)
        {
            badges.Children.Add(Ui.Badge("Source link"));
        }

        if (_possibleUpdates.Contains(mod.Name))
        {
            badges.Children.Add(Ui.Badge("Update available", "accent"));
        }

        if (_buildMismatchNames.Contains(mod.Name))
        {
            badges.Children.Add(Ui.Badge("Build mismatch", "danger"));
        }

        if (badges.Children.Count > 0)
        {
            body.Children.Add(badges);
        }

        ToggleSwitch enable = Ui.Toggle(
            $"Enable {mod.Name}",
            mod.Enabled,
            value => SetModEnabled(mod, value),
            "Enabling deploys on the next deploy; disabling unloads this mod.",
            "",
            "");
        enable.Margin = new Thickness(10, 0, 0, 0);
        enable.VerticalAlignment = VerticalAlignment.Top;

        var check = new CheckBox
        {
            IsChecked = _bulkSelected.Contains(mod.Id),
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 2, 9, 0),
        };
        AutomationProperties.SetName(check, $"Select {mod.Name} for bulk actions");
        AutomationProperties.SetHelpText(check, "Space toggles selection. Bulk actions appear above the list.");
        check.IsCheckedChanged += (_, _) =>
        {
            if (check.IsChecked == true)
            {
                _bulkSelected.Add(mod.Id);
            }
            else
            {
                _bulkSelected.Remove(mod.Id);
            }

            UpdateBulkBar();
        };

        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };
        row.Children.Add(check);
        Grid.SetColumn(body, 1);
        row.Children.Add(body);
        Grid.SetColumn(enable, 2);
        row.Children.Add(enable);

        var card = new Border { Child = row, Padding = new Thickness(11, 9) };
        card.Classes.Add("card");
        return card;
    }

    private void SetModEnabled(ModRecord mod, bool enabled)
    {
        if (mod.Enabled == enabled)
        {
            return;
        }

        _viewModel.Toggle(mod, enabled);
        // Rebuilding the virtualized list from inside the switch's own event can recycle the
        // control that is still raising it; do it after the event completes.
        Dispatcher.UIThread.Post(RefreshAll, DispatcherPriority.Background);
    }

    private void MarkConfigDirty()
    {
        _configDirty = true;
        if (_configDirtyBadge is not null)
        {
            _configDirtyBadge.IsVisible = true;
        }
    }

    private static Border KindBadge(string kind) => Ui.Badge(kind, kind switch
    {
        "Script" => "warn",
        "Model" => "good",
        "Texture" => "accent",
        "Archive" => "accent",
        _ => null,
    });

    private void RefreshDetail()
    {
        Ui.Clear(_detailPanel);
        var mod = _viewModel.Get(_selectedModId);
        if (mod is null)
        {
            _detailModId = null;
            _configDirty = false;
            var empty = Ui.VStack(10);
            empty.Children.Add(Ui.H2("No mod selected"));
            empty.Children.Add(Ui.Btn("Open Add mods →",
                () => Ui.RunGuarded(this, "Add mods", ShowAddModsAsync), "link",
                "Import files, fetch a download link, or build a mod"));
            _detailPanel.Children.Add(Ui.Panel(empty, "panel-accent"));
            return;
        }

        _detailConfigTarget = ModConfig.ConfigDestination(_viewModel.ManifestFor(mod));
        Dictionary<string, string> values;
        try
        {
            values = _viewModel.ConfigValues(mod).ToDictionary(
                pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
        }
        catch (Exception)
        {
            values = new Dictionary<string, string>(mod.Config, StringComparer.Ordinal);
        }

        _detailValues = values;
        bool sameMod = string.Equals(_detailModId, mod.Id, StringComparison.Ordinal);
        bool keepDirty = sameMod && _configDirty;
        _detailModId = mod.Id;
        if (!sameMod)
        {
            _detailTab = 0;
            _showAllFiles = false;
            _fieldReaders.Clear();
            _customRows.Clear();
        }

        if (keepDirty)
        {
            // Keep the edited Configure tab cached; only the visible tab is rebuilt with fresh data.
            if (_detailTab != 1)
            {
                _detailCache.Remove(_detailTab);
            }
        }
        else
        {
            _detailCache.Clear();
            _configDirty = false;
            _configDirtyBadge = null;
        }

        _detailPanel.Children.Add(BuildDetailHeader(mod, values.Count));
        _detailPanel.Children.Add(BuildDetailTabHost(mod));
    }

    private Control BuildDetailTabHost(ModRecord mod)
    {
        var root = Ui.VStack(10);
        _detailTabs = Ui.Tabs(DetailTabNames, _detailTab, index =>
        {
            _detailTab = index;
            ShowDetailTab();
        }, "Mod detail");
        _detailHost = new ContentControl
        {
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Top,
        };
        root.Children.Add(_detailTabs.Root);
        root.Children.Add(_detailHost);
        ShowDetailTab();
        return root;
    }

    private void ShowDetailTab()
    {
        if (_detailHost is null || _detailModId is null)
        {
            return;
        }

        var mod = _viewModel.Get(_detailModId);
        if (mod is null)
        {
            return;
        }

        _detailTabs.Select(_detailTab, notify: false);
        if (!_detailCache.TryGetValue(_detailTab, out Control? content))
        {
            content = BuildDetailTabContent(_detailTab, mod);
            _detailCache[_detailTab] = content;
        }

        _detailHost.Content = content;
    }

    private Control BuildDetailTabContent(int tab, ModRecord mod) => tab switch
    {
        1 => BuildVariablesCard(mod, _detailValues, _detailConfigTarget),
        2 => BuildFilesCard(mod),
        3 => BuildVariantsCard(mod),
        4 => BuildDependenciesTab(mod),
        5 => BuildModActivityTab(mod),
        _ => BuildOverviewCard(mod, _detailConfigTarget),
    };

    private Control BuildDependenciesTab(ModRecord mod)
    {
        var root = Ui.VStack(14);

        var warnings = _viewModel.RequirementWarnings(mod);
        if (warnings.Count > 0)
        {
            root.Children.Add(BuildRequirementsCard(warnings));
        }
        else
        {
            var (noneCard, noneBody) = SectionCard("Dependency & version notes");
            noneBody.Children.Add(Ui.Muted("This mod declares no requirements.", true, 11.5));
            root.Children.Add(noneCard);
        }

        var (planCard, planBody) = SectionCard("Deploy plan",
            "Dependencies come first. Nothing is enabled automatically.");
        try
        {
            DependencyPlan plan = _viewModel.DependencyPlanFor(mod);
            if (plan.Ordered.Count == 0)
            {
                planBody.Children.Add(Ui.Muted("Nothing to order.", true, 11.5));
            }
            else
            {
                foreach (ModRecord item in plan.Ordered.Take(30))
                {
                    var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto") };
                    row.Children.Add(Ui.Text(item.Name, null, true, 12));
                    Border deployed = Ui.Badge(item.Installed ? "Deployed" : "Not deployed",
                        item.Installed ? "good" : null);
                    deployed.Margin = new Thickness(8, 0);
                    Grid.SetColumn(deployed, 1);
                    row.Children.Add(deployed);
                    Border enabled = Ui.Badge(item.Enabled ? "Enabled" : "Disabled",
                        item.Enabled ? "accent" : "warn");
                    Grid.SetColumn(enabled, 2);
                    row.Children.Add(enabled);
                    planBody.Children.Add(row);
                }

                if (plan.Ordered.Count > 30)
                {
                    planBody.Children.Add(Ui.Muted($"+{plan.Ordered.Count - 30} more mod(s).", true, 11));
                }
            }

            if (plan.ToDeploy.Count > 0)
            {
                planBody.Children.Add(Ui.Muted(
                    $"{plan.ToDeploy.Count} enabled mod(s) in this chain are not deployed yet.",
                    true, 11.5));
            }

            if (plan.Missing.Count > 0)
            {
                planBody.Children.Add(Ui.Banner("warn", "Missing requirements",
                    string.Join(", ", plan.Missing.Take(8))));
            }

            if (plan.Disabled.Count > 0)
            {
                planBody.Children.Add(Ui.Banner("warn", "Disabled dependencies",
                    string.Join(", ", plan.Disabled.Take(8))
                    + " — enable them yourself; nothing is enabled automatically."));
            }

            if (plan.Cycles.Count > 0)
            {
                planBody.Children.Add(Ui.Banner("danger", "Dependency cycle",
                    string.Join(", ", plan.Cycles.Take(8))));
            }
        }
        catch (Exception exception)
        {
            planBody.Children.Add(Ui.Muted(exception.Message, true, 11.5));
        }

        var actions = new WrapPanel();
        actions.Children.Add(Spaced(Ui.Btn("Open load order", () => Go(Pages.LoadOrder), "soft chip")));
        if (mod.SourceUrl.Length > 0)
        {
            actions.Children.Add(Spaced(Ui.BusyBtn("Check for update", () => CheckModUpdateAsync(mod), "ghost chip",
                "Read the saved source page; no download.")));
            actions.Children.Add(Spaced(Ui.BusyBtn("Update from source", () => UpdateModAsync(mod), "ghost chip",
                "Download and replace after confirmation.")));
        }

        actions.Children.Add(Spaced(Ui.BusyBtn("Replace from file…", ReplaceSelectedAsync, "ghost chip",
            "Update this mod, keeping its place and settings.")));
        planBody.Children.Add(actions);
        root.Children.Add(planCard);

        var downloadable = mod.Requirements
            .Where(requirement => requirement.SourceUrl.Length > 0)
            .ToList();
        if (downloadable.Count > 0)
        {
            var (downloadCard, downloadBody) = SectionCard("Download requirements",
                "Explicit, confirmed, https only");
            downloadBody.Children.Add(Ui.Muted(
                "Nothing downloads until you press a button. The link comes from the mod's manifest, "
                + "and a declared SHA-256 is verified before import.",
                true, 11));
            foreach (PackageRequirement requirement in downloadable.Take(20))
            {
                PackageRequirement captured = requirement;
                var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
                var info = Ui.VStack(2);
                info.Children.Add(Ui.Text(requirement.Name, null, false, 12.5, FontWeight.SemiBold));
                info.Children.Add(Ui.Mono(requirement.SourceUrl, true));
                info.Children.Add(Ui.Muted(
                    requirement.Sha256.Length == 64 ? "SHA-256 declared" : "No hash declared",
                    false, 10.5));
                row.Children.Add(info);

                var download = Ui.BusyBtn("Download…", () => DownloadRequirementAsync(captured), "primary chip");
                download.Margin = new Thickness(10, 0, 0, 0);
                download.VerticalAlignment = VerticalAlignment.Center;
                Grid.SetColumn(download, 1);
                row.Children.Add(download);
                downloadBody.Children.Add(Ui.Inset(row, new Thickness(12, 9)));
            }

            root.Children.Add(downloadCard);
        }

        return root;
    }

    private async Task DownloadRequirementAsync(PackageRequirement requirement)
    {
        if (!requirement.SourceUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        string host = Uri.TryCreate(requirement.SourceUrl, UriKind.Absolute, out Uri? uri)
            ? uri.Host
            : requirement.SourceUrl;
        bool confirmed = await Dialogs.Confirm(this, "Download requirement",
            $"Download “{requirement.Name}” from {host}?\n\n"
            + "Only the declared https link is used. "
            + (requirement.Sha256.Length == 64
                ? "The declared SHA-256 is verified before import. "
                : "No hash is declared, so only the normal package validation applies. ")
            + "It follows your import settings for enabling new mods.",
            "Download");
        if (!confirmed)
        {
            return;
        }

        var hashes = requirement.Sha256.Length == 64
            ? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                [requirement.SourceUrl] = requirement.Sha256,
            }
            : null;
        await ImportFromUrlAsync(requirement.SourceUrl, startFetch: true, expectedSha256: hashes);
        RefreshAll();
    }

    private Control BuildModActivityTab(ModRecord mod)
    {
        var root = Ui.VStack(14);

        var (factsCard, factsBody) = SectionCard("Deployment");
        factsBody.Children.Add(Ui.PropertyGrid(new (string Label, string Value)[]
        {
            ("Status", mod.Installed ? "Deployed" : "Not deployed"),
            ("Deployed at", mod.LoadedAt ?? "Never"),
            ("Load order", $"#{(mod.Priority + 1).ToString(CultureInfo.InvariantCulture)}"),
            ("Install id", string.IsNullOrWhiteSpace(mod.InstallId) ? "None" : mod.InstallId),
            ("Deployed files", mod.InstalledFiles.Count.ToString(CultureInfo.InvariantCulture)),
            ("Source link", mod.SourceUrl.Length > 0 ? mod.SourceUrl : "None"),
        }));
        root.Children.Add(factsCard);

        var (card, body) = SectionCard("History for this mod");
        var entries = _services.History.Current.Entries
            .Where(entry => string.Equals(entry.Mod, mod.Name, StringComparison.OrdinalIgnoreCase))
            .Take(40)
            .ToList();
        if (entries.Count == 0)
        {
            body.Children.Add(Ui.Muted("No history entries for this mod yet.", true, 11.5));
        }
        else
        {
            foreach (var entry in entries)
            {
                var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };
                row.Children.Add(Ui.Badge(entry.Action, "accent"));
                var detail = Ui.Muted(entry.Detail, true, 11);
                detail.Margin = new Thickness(9, 0, 9, 0);
                detail.VerticalAlignment = VerticalAlignment.Center;
                Grid.SetColumn(detail, 1);
                row.Children.Add(detail);
                var time = Ui.Mono(entry.Time);
                time.VerticalAlignment = VerticalAlignment.Center;
                Grid.SetColumn(time, 2);
                row.Children.Add(time);
                body.Children.Add(row);
            }
        }

        root.Children.Add(card);
        return root;
    }

    private Border BuildDetailHeader(ModRecord mod, int variableCount)
    {
        var body = Ui.VStack(10);
        body.Children.Add(Ui.Display(mod.Name));
        if (!string.IsNullOrWhiteSpace(mod.Description) && mod.Description != "No description provided.")
        {
            body.Children.Add(Ui.Text(mod.Description, "prose muted", true, 14));
        }

        bool fomodChoices = !mod.HasManifest && mod.AutoDeploy
            && _viewModel.FomodFor(mod) is not null
            && _viewModel.GroupsFor(mod).Count > 0;
        var badges = new WrapPanel();
        badges.Children.Add(Ui.Badge(mod.Installed ? "Deployed" : "In library", mod.Installed ? "good" : null));
        badges.Children.Add(Ui.Badge(mod.Enabled ? "Enabled" : "Disabled", mod.Enabled ? "accent" : "warn"));
        badges.Children.Add(Ui.Badge(
            mod.HasManifest
                ? "Manifest"
                : fomodChoices
                    ? "FOMOD choices"
                    : mod.AutoDeploy ? "Auto-deploy" : "Catalogued",
            mod.HasManifest || fomodChoices || mod.AutoDeploy ? null : "warn"));
        if (variableCount > 0)
        {
            badges.Children.Add(Ui.Badge($"{variableCount} value(s)", "accent"));
        }

        if (mod.InstalledFiles.Count > 0)
        {
            badges.Children.Add(Ui.Badge($"{mod.InstalledFiles.Count} deployed file(s)", "good"));
        }

        if (!string.IsNullOrWhiteSpace(mod.InstallId))
        {
            string install = mod.InstallId;
            badges.Children.Add(Ui.Badge("Install " + (install.Length > 8 ? install[..8] : install)));
        }

        body.Children.Add(badges);
        body.Children.Add(Ui.AccentRule(4, 4));

        var actions = new WrapPanel();
        actions.Children.Add(Spaced(Ui.BusyBtn(mod.Installed ? "Sync values" : "Deploy", DeploySelectedAsync, "primary",
            "Deploy this mod and write its values into the target folder.")));
        actions.Children.Add(Spaced(Ui.Btn(mod.Enabled ? "Disable" : "Enable", () => ToggleSelected(mod), "ghost chip")));
        actions.Children.Add(Spaced(Ui.BusyBtn("Rename", () => RenameAsync(mod), "ghost chip")));
        actions.Children.Add(Spaced(Ui.BusyBtn("Verify hash", () => VerifySelectedAsync(mod), "ghost chip")));
        actions.Children.Add(Spaced(Ui.Btn("Show file", () => RevealInExplorer(Path.Combine(_services.ModsDir, mod.Package)),
            "ghost chip", "Reveal the package archive in File Explorer")));
        if (mod.Installed)
        {
            actions.Children.Add(Spaced(Ui.BusyBtn("Unload", () => UnloadAsync(mod), "soft chip")));
        }

        actions.Children.Add(Spaced(Ui.BusyBtn("Remove", () => RemoveAsync(mod), "danger chip")));
        body.Children.Add(actions);

        return Ui.Panel(body, "panel-accent");
    }

    private Border BuildOverviewCard(ModRecord mod, string? target)
    {
        var (card, body) = SectionCard("Mod details");
        var grid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("170,*"),
            RowDefinitions = new RowDefinitions("Auto,Auto,Auto,Auto,Auto,Auto,Auto"),
        };
        AddDetailRow(grid, 0, "Package", mod.Package);
        AddDetailRow(grid, 1, "Kind", $"{mod.Kind} — {ModClassifier.Hint(mod.Kind)}");
        AddDetailRow(grid, 2, "Deploys", _viewModel.DeployableSummary(mod));
        AddDetailRow(grid, 3, "SHA-256", mod.Sha256.Length > 36 ? mod.Sha256[..36] + "…" : mod.Sha256);
        AddDetailRow(grid, 4, "Config output", target ?? "Not declared (app-only)");
        AddDetailRow(grid, 5, "Deployed at", mod.LoadedAt ?? "Not deployed");
        AddDetailRow(grid, 6, "Load order", $"#{(mod.Priority + 1).ToString(CultureInfo.InvariantCulture)}");
        body.Children.Add(grid);

        var sourceRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto") };
        sourceRow.Margin = new Thickness(0, 8, 0, 0);
        var source = mod.SourceUrl.Length > 0
            ? Ui.Mono(mod.SourceUrl, true)
            : Ui.Muted("No source link saved. Update checks need an https:// link.", true, 11);
        source.VerticalAlignment = VerticalAlignment.Center;
        sourceRow.Children.Add(source);

        var change = Ui.Btn(mod.SourceUrl.Length > 0 ? "Change link" : "Attach link", () =>
            Ui.RunGuarded(this, "Source link", () => EditSourceUrlAsync(mod)), "ghost chip",
            "Save an https:// source link so update checks can run for this mod");
        change.Margin = new Thickness(10, 0, 0, 0);
        Grid.SetColumn(change, 1);
        sourceRow.Children.Add(change);

        if (mod.SourceUrl.Length > 0)
        {
            var clear = Ui.Btn("Clear", () =>
                Ui.RunGuarded(this, "Source link", () => ClearSourceUrlAsync(mod)), "ghost chip");
            clear.Margin = new Thickness(6, 0, 0, 0);
            Grid.SetColumn(clear, 2);
            sourceRow.Children.Add(clear);
        }

        body.Children.Add(sourceRow);
        return card;
    }

    private async Task EditSourceUrlAsync(ModRecord mod)
    {
        string? url = await Dialogs.Prompt(this, "Source link",
            "Absolute https:// link used by update checks. Leave empty to clear:", mod.SourceUrl);
        if (url is null)
        {
            return;
        }

        try
        {
            _viewModel.SetSourceUrl(mod, url.Trim());
            RefreshAll();
            Notify("Source link saved.", "good");
        }
        catch (Exception exception)
        {
            await Dialogs.Info(this, "Could not save the source link", exception.Message);
        }
    }

    private async Task ClearSourceUrlAsync(ModRecord mod)
    {
        bool confirmed = await Dialogs.Confirm(this, "Clear source link",
            "Remove the saved source link? Update checks will not run for this mod.",
            "Clear", true);
        if (!confirmed)
        {
            return;
        }

        try
        {
            _viewModel.SetSourceUrl(mod, "");
            RefreshAll();
        }
        catch (Exception exception)
        {
            await Dialogs.Info(this, "Could not clear the source link", exception.Message);
        }
    }

    private Border BuildRequirementsCard(IReadOnlyList<string> warnings)
    {
        var (card, body) = SectionCard("Dependency & version notes");
        body.Children.Add(Ui.Muted(
            "Advisory only: nothing is installed, downloaded or executed from these declarations.",
            true, 11));
        foreach (string warning in warnings.Take(12))
        {
            var row = Ui.HStack(8);
            row.Children.Add(Ui.Badge("!", "warn"));
            row.Children.Add(Ui.Muted(warning, true, 11.5));
            body.Children.Add(row);
        }

        if (warnings.Count > 12)
        {
            body.Children.Add(Ui.Muted($"+{warnings.Count - 12} more", true, 11));
        }

        return card;
    }

    private Border BuildVariablesCard(ModRecord mod, Dictionary<string, string> values, string? target)
    {
        var (card, body) = SectionCard("Configuration values");

        _fieldReaders.Clear();
        _customRows.Clear();
        _configDirty = false;
        _configDirtyBadge = Ui.Badge("Unsaved changes", "warn");
        _configDirtyBadge.IsVisible = false;

        var schema = _viewModel.SchemaFor(mod);
        if (schema.Count > 0)
        {
            var form = Ui.VStack(10);
            foreach (var field in schema)
            {
                BuildFieldRow(form, field, values.TryGetValue(field.Key, out string? value) ? value : field.DefaultValue);
            }

            body.Children.Add(form);
        }
        else
        {
            body.Children.Add(Ui.Muted("No declared schema — use custom entries below.", true));
        }

        body.Children.Add(Ui.Rule(6, 2));
        var customHeader = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        customHeader.Children.Add(Ui.H2("Custom entries"));
        var addCustom = Ui.Btn("+ Add entry", () => AddCustomRow(), "ghost chip");
        Grid.SetColumn(addCustom, 1);
        customHeader.Children.Add(addCustom);
        body.Children.Add(customHeader);

        _customRowsPanel = Ui.VStack(8);
        body.Children.Add(_customRowsPanel);
        var declared = schema.Select(field => field.Key).ToHashSet(StringComparer.Ordinal);
        foreach (var pair in values.Where(pair => !declared.Contains(pair.Key)))
        {
            AddCustomRow(pair.Key, pair.Value);
        }

        var actions = Ui.HStack(10);
        actions.HorizontalAlignment = HorizontalAlignment.Right;
        actions.Margin = new Thickness(0, 6, 0, 0);
        actions.Children.Add(_configDirtyBadge);
        actions.Children.Add(Ui.BusyBtn("Reset defaults", () => ResetVariablesAsync(mod), "ghost"));
        actions.Children.Add(Ui.BusyBtn("Save values", async () => { await SaveVariablesAsync(mod); }, "primary"));
        if (mod.Installed)
        {
            actions.Children.Add(Ui.BusyBtn("Save & redeploy", () => SaveAndRedeployAsync(mod), "soft",
                "Save these values, then write them into the target folder."));
        }

        body.Children.Add(actions);

        return card;
    }

    private Border BuildVariantsCard(ModRecord mod)
    {
        var (card, body) = SectionCard("Installer variants");
        var manifest = _viewModel.ManifestFor(mod);
        var fomod = _viewModel.FomodFor(mod);
        var groups = _viewModel.GroupsFor(mod);
        bool fomodChoices = manifest is null && fomod is not null && groups.Count > 0;
        var selected = mod.SelectedFileGroups.Count > 0
            ? mod.SelectedFileGroups.ToHashSet(StringComparer.OrdinalIgnoreCase)
            : groups.Where(group => group.DefaultSelected)
                .Select(group => group.Id)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

        if (groups.Count > 0)
        {
            body.Children.Add(Ui.Muted(
                fomodChoices
                    ? "Choose declared FOMOD option files. Only these mappings are used; scripts, conditions and dependency flags are not evaluated. Base files are always deployed."
                    : "Choose optional file groups. Base files are always deployed; saved choices travel in .vmmpack modlists.",
                true, 11));
            foreach (var group in groups)
            {
                bool included = selected.Contains(group.Id);
                var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
                var info = Ui.VStack(3);
                info.Children.Add(Ui.Text(group.Label, null, true, 12.5, FontWeight.SemiBold));
                if (group.Description.Length > 0)
                {
                    info.Children.Add(Ui.Muted(group.Description, true, 11));
                }

                info.Children.Add(Ui.Mono($"{group.Files.Count} file(s) · {group.Id}", true));
                row.Children.Add(info);

                var toggle = Ui.Btn(included ? "Included" : "Skipped", () =>
                {
                    if (included)
                    {
                        selected.Remove(group.Id);
                    }
                    else
                    {
                        selected.Add(group.Id);
                    }

                    _viewModel.SelectFileGroups(mod, selected.ToList());
                    RefreshDetail();
                }, included ? "soft chip" : "ghost chip");
                Grid.SetColumn(toggle, 1);
                row.Children.Add(toggle);
                body.Children.Add(row);
            }

            if (fomodChoices && selected.Count == 0)
            {
                body.Children.Add(Ui.Muted(
                    "No FOMOD option is selected yet; only base files will deploy.",
                    true, 11));
            }

            if (mod.Installed)
            {
                body.Children.Add(Ui.Muted(
                    "Already deployed: unload this package and deploy again to apply a changed variant.",
                    true, 11));
            }
        }
        else
        {
            body.Children.Add(Ui.Muted("This package has no selectable file groups.", true));
        }

        if (fomod is not null)
        {
            body.Children.Add(Ui.Rule(8, 2));
            var header = Ui.HStack(6);
            header.Children.Add(Ui.Badge("FOMOD", "accent"));
            header.Children.Add(Ui.Text(fomod.Name.Length > 0 ? fomod.Name : "Installer options", null, true, 12.5));
            body.Children.Add(header);
            body.Children.Add(Ui.Muted(
                fomodChoices
                    ? "Read-only preview. Scripts and dependency conditions are not run or resolved."
                    : "Read-only preview — this package uses its manifest's file groups. Scripts and dependency conditions are not run or resolved.",
                true, 11));

            foreach (var step in fomod.Steps.Take(8))
            {
                body.Children.Add(Ui.Muted(step.Name.Length > 0 ? step.Name : "Step", true, 11.5));
                foreach (var group in step.Groups.Take(10))
                {
                    string options = string.Join(" · ", group.Options.Select(option =>
                        option.Files.Count > 0 ? $"{option.Name} ({option.Files.Count})" : option.Name)
                        .Take(8));
                    if (group.Options.Count > 8)
                    {
                        options += $" · +{group.Options.Count - 8} more";
                    }

                    body.Children.Add(Ui.Inset(
                        Ui.Mono($"{group.Name}: {options}", true), new Thickness(10, 4)));
                }

                if (step.Groups.Count > 10)
                {
                    body.Children.Add(Ui.Muted($"+{step.Groups.Count - 10} more group(s) in this step.", true, 10.5));
                }
            }

            if (fomod.Steps.Count > 8)
            {
                body.Children.Add(Ui.Muted($"+{fomod.Steps.Count - 8} more step(s).", true, 11));
            }

            var notes = _viewModel.FomodNotesFor(mod);
            if (notes.Count > 0)
            {
                body.Children.Add(Ui.Muted("FOMOD declaration notes:", true, 11));
                foreach (string note in notes.Take(5))
                {
                    body.Children.Add(Ui.Muted("· " + note, true, 10.5));
                }
            }
        }

        return card;
    }

    private Border BuildFilesCard(ModRecord mod)
    {
        var (card, body) = SectionCard("Deployable files");
        try
        {
            var patches = TextPatches.Parse(_viewModel.ManifestFor(mod));
            if (patches.Count > 0)
            {
                body.Children.Add(Ui.Banner("info",
                    $"{patches.Count} declared text patch(es)",
                    "Targets: " + string.Join(", ", patches.Select(patch => patch.File).Take(6))
                    + ". The manager applies key/value edits; it never executes package code."));
            }
        }
        catch (Exception exception)
        {
            body.Children.Add(Ui.Muted(
                "Text patch declarations could not be read: " + exception.Message, true, 11));
        }

        List<PackageFile> files;
        try
        {
            files = _viewModel.FilesFor(mod).ToList();
        }
        catch (PackageException exception)
        {
            body.Children.Add(Ui.Muted(exception.Message));
            return card;
        }

        if (files.Count == 0)
        {
            body.Children.Add(Ui.Muted("No deployable files in this package."));
            return card;
        }

        foreach (var file in (_showAllFiles ? files : files.Take(25)))
        {
            body.Children.Add(Ui.Inset(Ui.Mono($"{file.Source}   →   {file.Destination}", true), new Thickness(12, 9)));
        }

        if (files.Count > 25)
        {
            if (_showAllFiles)
            {
                body.Children.Add(Ui.Muted("All files shown.", true, 11));
            }
            else
            {
                body.Children.Add(Ui.Btn($"Show all {files.Count} files", () =>
                {
                    _showAllFiles = true;
                    _detailCache.Remove(2);
                    ShowDetailTab();
                }, "ghost chip"));
            }
        }

        return card;
    }

    private void BuildFieldRow(StackPanel parent, ConfigField field, string value)
    {
        Control input;
        switch (field.Type)
        {
            case "bool":
            {
                var toggle = new ToggleSwitch
                {
                    IsChecked = value == "true",
                    OnContent = "On",
                    OffContent = "Off",
                    MinHeight = 42,
                    VerticalAlignment = VerticalAlignment.Center,
                    HorizontalAlignment = HorizontalAlignment.Right,
                };
                _fieldReaders.Add((field, () => toggle.IsChecked == true ? "true" : "false"));
                toggle.IsCheckedChanged += (_, _) => MarkConfigDirty();
                input = toggle;
                break;
            }
            case "choice":
            {
                var combo = Ui.Drop(field.Options, value, _ => { }, field.Label);
                combo.MinHeight = 44;
                combo.SelectionChanged += (_, _) => MarkConfigDirty();
                _fieldReaders.Add((field, () => combo.SelectedItem as string ?? field.Options.FirstOrDefault() ?? ""));
                input = combo;
                break;
            }
            case "int":
            case "float":
            {
                bool integral = field.Type == "int";
                var numeric = new NumericUpDown
                {
                    Minimum = SafeDecimal(field.Min, -1000000d),
                    Maximum = SafeDecimal(field.Max, 1000000d),
                    Increment = SafeDecimal(field.Step, integral ? 1d : 0.1d),
                    FormatString = integral ? "0" : "0.######",
                    Value = decimal.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out decimal parsed)
                        ? parsed
                        : decimal.TryParse(field.DefaultValue, NumberStyles.Float, CultureInfo.InvariantCulture, out decimal fallback)
                            ? fallback
                            : 0m,
                };
                _fieldReaders.Add((field, () => integral
                    ? Math.Round((double)(numeric.Value ?? 0m)).ToString(CultureInfo.InvariantCulture)
                    : ((double)(numeric.Value ?? 0m)).ToString("0.######", CultureInfo.InvariantCulture)));
                numeric.ValueChanged += (_, _) => MarkConfigDirty();
                input = numeric;
                break;
            }
            default:
            {
                var textBox = new TextBox { Text = value, MinHeight = 44 };
                textBox.TextChanged += (_, _) => MarkConfigDirty();
                _fieldReaders.Add((field, () => textBox.Text ?? ""));
                input = textBox;
                break;
            }
        }

        var details = Ui.VStack(4);
        details.Children.Add(Ui.Text(field.Label, null, true, null, FontWeight.SemiBold));
        if (field.Min is double min && field.Max is double max && field.Type is "int" or "float")
        {
            details.Children.Add(Ui.Mono(
                $"Range {min.ToString(CultureInfo.InvariantCulture)}–{max.ToString(CultureInfo.InvariantCulture)}",
                true));
        }

        if (!string.IsNullOrWhiteSpace(field.Description))
        {
            details.Children.Add(Ui.Text(field.Description, "muted", true, 11.5));
        }

        details.VerticalAlignment = VerticalAlignment.Center;
        input.VerticalAlignment = VerticalAlignment.Center;
        AutomationProperties.SetName(input, field.Label);
        AutomationProperties.SetHelpText(input,
            string.IsNullOrWhiteSpace(field.Description) ? field.Label : field.Description);
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("2*,3*") };
        row.Children.Add(details);
        input.Margin = new Thickness(14, 0, 0, 0);
        Grid.SetColumn(input, 1);
        row.Children.Add(input);
        parent.Children.Add(Ui.Inset(row, new Thickness(16, 12)));
    }

    private long ModSize(ModRecord mod)
    {
        try
        {
            var info = new FileInfo(Path.Combine(_services.ModsDir, mod.Package));
            return info.Exists ? info.Length : 0;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return 0;
        }
    }

    private static decimal SafeDecimal(double? value, double fallback)
    {
        double number = value ?? fallback;
        number = Math.Clamp(number, -1000000d, 1000000d);
        return (decimal)number;
    }

    private void AddCustomRow(string key = "", string value = "")
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*,Auto") };
        var keyBox = new TextBox { Watermark = "key", Text = key };
        var valueBox = new TextBox { Watermark = "value", Text = value, Margin = new Thickness(8, 0, 8, 0) };
        AutomationProperties.SetName(keyBox, "Custom entry key");
        AutomationProperties.SetHelpText(keyBox, "Leave empty to drop the entry; a value without a key is reported before saving.");
        AutomationProperties.SetName(valueBox, "Custom entry value");
        keyBox.TextChanged += (_, _) => MarkConfigDirty();
        valueBox.TextChanged += (_, _) => MarkConfigDirty();
        var row = new Border { Child = grid, Padding = new Thickness(10) };
        row.Classes.Add("tight");
        var remove = Ui.IconBtn("×", () =>
        {
            _customRows.RemoveAll(entry => entry.Row == row);
            _customRowsPanel.Children.Remove(row);
        }, "Remove entry");

        Grid.SetColumn(valueBox, 1);
        Grid.SetColumn(remove, 2);
        grid.Children.Add(keyBox);
        grid.Children.Add(valueBox);
        grid.Children.Add(remove);

        _customRowsPanel.Children.Add(row);
        _customRows.Add((row, keyBox, valueBox));
    }

    private static void AddDetailRow(Grid grid, int row, string label, string value)
    {
        var name = Ui.Muted(label, false, 12);
        var content = Ui.Text(value, "mono", true);
        Grid.SetRow(name, row);
        Grid.SetRow(content, row);
        Grid.SetColumn(content, 1);
        name.Margin = new Thickness(0, 0, 12, 7);
        content.Margin = new Thickness(0, 0, 0, 7);
        grid.Children.Add(name);
        grid.Children.Add(content);
    }
}
