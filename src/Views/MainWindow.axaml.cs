using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using ViModManager.Core;
using ViModManager.Models;
using ViModManager.ViewModels;

namespace ViModManager.Views;

public partial class MainWindow : Window
{
    private const string WorkspaceGroup = "WORKSPACE";
    private const string SetupGroup = "SETUP";
    private const string HistoryGroup = "HISTORY";
    private const string SystemGroup = "SYSTEM";

    private static readonly (string Title, string Subtitle, string Icon, string Group)[] Sections =
    {
        ("Home", "What your game looks like right now", Icons.Overview, WorkspaceGroup),
        ("Library", "Mods, files and updates", Icons.Library, WorkspaceGroup),
        ("Load order", "Deployment priority and overlaps", Icons.Order, WorkspaceGroup),
        ("Profiles", "Saved setups and offline collections", Icons.Profiles, SetupGroup),
        ("Game", "Integration, saves and sessions", Icons.Deploy, SetupGroup),
        ("Target", "Folder, snapshots, scripts and containers", Icons.FolderOpen, SetupGroup),
        ("Activity", "History and recycle bin", Icons.History, HistoryGroup),
        ("Settings", "Appearance, behaviour, storage and about", Icons.Settings, SystemGroup),
    };

    /// <summary>Display order of the sidebar; page indices stay stable so links never drift.</summary>
    private static readonly int[] NavOrder =
    {
        Pages.Home, Pages.Library, Pages.LoadOrder, Pages.Profiles,
        Pages.Game, Pages.Target, Pages.Activity, Pages.Settings,
    };

    private static readonly string[] StartPageChoices =
        Sections.Select(section => section.Title).ToArray();

    private readonly AppServices _services;
    private readonly MainViewModel _viewModel;
    private readonly Dictionary<int, Control> _pages = new();
    private readonly Dictionary<int, Func<Control>> _pageBuilders = new();
    private readonly Dictionary<int, ToggleButton> _navButtons = new();
    private readonly List<(ConfigField Field, Func<string> Read)> _fieldReaders = new();
    private readonly List<(Border Row, TextBox Key, TextBox Value)> _customRows = new();
    private readonly Dictionary<string, (Button Button, Border Swatch)> _colorRows = new();
    private readonly Dictionary<string, Border> _presetCards = new();
    private readonly Dictionary<string, Button> _cornerButtons = new();
    private readonly Queue<string> _protocolLinks = new();
    private FileSystemWatcher? _protocolWatcher;
    private bool _protocolImportRunning;
    private bool _windowReady;
    private readonly Dictionary<int, TabPage> _tabPages = new();

    private ContentControl _pageHost = null!;
    private TextBlock _pageTitle = null!;
    private TextBlock _subtitleText = null!;
    private Border _statusPill = null!;
    private TextBlock _statusDetail = null!;
    private Button _undoPill = null!;
    private TextBlock _targetFolders = null!;
    private TextBlock _sideTargetPath = null!;
    private TextBlock _sideDeployment = null!;
    private TextBlock _sideProfile = null!;
    private Border _statusDot = null!;
    private Button _statusCard = null!;
    private Border _busyPill = null!;
    private TextBlock _busyText = null!;
    private ProgressBar _busyBar = null!;
    private int _busyCount;

    private int _shellDriftMods;
    private int _shellDriftFiles;
    private int _shellMissingDeps;
    private string _shellDriftPath = "";
    private bool _shellDriftScanning;

    // ---- page-owned state (declared here so every partial page can share it) ----
    private StackPanel _modCards = null!;
    private StackPanel _detailPanel = null!;
    private StackPanel _customRowsPanel = null!;
    private TextBox _search = null!;
    private ComboBox _typeFilter = null!;
    private ComboBox _statusFilter = null!;
    private TextBlock _libraryCount = null!;
    private string _kindFilter = "All";
    private string _statusFilterValue = "All";
    private StackPanel _orderPanel = null!;
    private StackPanel _conflictPanel = null!;
    private StackPanel _profilesPanel = null!;
    private TextBox _profileName = null!;
    private StackPanel _activityPanel = null!;
    private StackPanel _healthContainer = null!;
    private TextBlock _statLibrary = null!;
    private TextBlock _statEnabled = null!;
    private TextBlock _statLoaded = null!;
    private TextBlock _statVariables = null!;
    private TextBox _historyBox = null!;
    private TextBox _historySearch = null!;
    private TextBox _targetPath = null!;
    private TextBlock _targetInfo = null!;
    private Slider _fontSizeSlider = null!;
    private TextBlock _fontSizeLabel = null!;
    private TextBlock _dataRootText = null!;
    private TextBlock _logPathText = null!;
    private TextBlock _colorTokenName = null!;
    private TextBlock _colorTokenHelp = null!;
    private Border _colorPreview = null!;
    private ColorWheelControl _colorWheel = null!;
    private Slider _colorBrightness = null!;
    private string? _selectedModId;
    private string _selectedColorKey = "accent";
    private bool _suppressFontEvent;
    private bool _suppressColorEvent;
    private int _pageIndex;

    private sealed class TabPage
    {
        public required TabStrip Strip { get; init; }
        public required ContentControl Host { get; init; }
        public required (string Label, Func<Control> Build, Action Refresh)[] Tabs { get; init; }
        public Dictionary<int, Control> Cache { get; } = new();
        public int Active { get; set; }
    }

    public MainWindow(AppServices services)
    {
        _services = services;
        _viewModel = services.ViewModel;
        InitializeComponent();
        RestoreWindowState();
        BuildUi();
        SetupProtocolLinks();
        SetupDragDrop();
        SetupShortcuts();
        ApplyDensity();
        RefreshShellState();
        _pageIndex = ResolveStartPage();
        Opened += OnWindowOpened;
        Closing += (_, _) => SaveWindowState();
        Go(_pageIndex);
    }

    private AppSettings Settings => _services.Settings.Current;

    // ------------------------------------------------------------- start page
    private int ResolveStartPage()
    {
        if (Settings.RememberLastPage)
        {
            int last = Settings.LastPage;
            // Older builds had ten destinations. Map their index onto the new eight so an
            // upgrade never opens an unrelated page.
            if (last < 0 || last >= Pages.Count)
            {
                last = last switch
                {
                    4 => Pages.Target,
                    5 or 9 => Pages.Activity,
                    6 => Pages.Settings,
                    7 => Pages.Library,
                    _ => Pages.Home,
                };
            }

            return Math.Clamp(last, 0, Pages.Count - 1);
        }

        return PageIndexFor(Settings.StartPage);
    }

    private static int PageIndexFor(string name)
    {
        for (int index = 0; index < Sections.Length; index++)
        {
            if (string.Equals(Sections[index].Title, name, StringComparison.OrdinalIgnoreCase))
            {
                return index;
            }
        }

        // Legacy start-page names from earlier releases map onto the new destinations.
        return name.Trim().ToLowerInvariant() switch
        {
            "overview" or "health" => Pages.Home,
            "assets" or "packages" => Pages.Library,
            "history" or "recycle bin" => Pages.Activity,
            "target folder" => Pages.Target,
            _ => Pages.Home,
        };
    }

    // ------------------------------------------------------------------ shell
    private void BuildUi()
    {
        RootGrid.ColumnDefinitions = new ColumnDefinitions("278,*");

        Border sidebar = BuildSidebar();
        sidebar.Margin = new Thickness(16, 16, 0, 16);
        Grid.SetColumn(sidebar, 0);
        RootGrid.Children.Add(sidebar);

        var content = new Grid { RowDefinitions = new RowDefinitions("Auto,*") };

        Control header = BuildHeader();
        header.Margin = new Thickness(26, 18, 26, 0);
        Grid.SetRow(header, 0);
        content.Children.Add(header);

        _pageHost = new ContentControl
        {
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Stretch,
            Margin = new Thickness(26, 0, 18, 18),
        };
        Grid.SetRow(_pageHost, 1);
        content.Children.Add(_pageHost);

        Grid.SetColumn(content, 1);
        RootGrid.Children.Add(content);

        BuildToastHost();

        _pageBuilders[Pages.Home] = BuildHomePage;
        _pageBuilders[Pages.Library] = BuildLibraryHost;
        _pageBuilders[Pages.LoadOrder] = BuildOrderPage;
        _pageBuilders[Pages.Profiles] = BuildProfilesHost;
        _pageBuilders[Pages.Game] = BuildGamePage;
        _pageBuilders[Pages.Target] = BuildTargetHost;
        _pageBuilders[Pages.Activity] = BuildActivityHost;
        _pageBuilders[Pages.Settings] = BuildSettingsPage;
    }

    private Border BuildSidebar()
    {
        var brandName = Ui.Text("VI Mod Manager", null, false, 15.5, FontWeight.Bold);
        brandName.VerticalAlignment = VerticalAlignment.Center;

        var brand = Ui.HStack(11);
        brand.Children.Add(Icons.LogoMark(42));
        brand.Children.Add(brandName);

        var versionBadge = Ui.Badge($"{AppInfo.DisplayVersion} · {AppInfo.Channel}", "accent");
        versionBadge.Margin = new Thickness(0, 8, 0, 0);
        versionBadge.HorizontalAlignment = HorizontalAlignment.Left;

        var brandBody = Ui.VStack(0);
        brandBody.Children.Add(brand);
        brandBody.Children.Add(versionBadge);
        var brandCard = new Border
        {
            Child = brandBody,
            Padding = new Thickness(12, 11),
            CornerRadius = new CornerRadius(14),
            Background = Ui.Brush("HeroBrush"),
            BorderBrush = Ui.Brush("AccentLineBrush"),
            BorderThickness = new Thickness(1),
        };

        var top = Ui.VStack(2);
        top.Children.Add(brandCard);
        top.Children.Add(Ui.Rule(10, 2));

        // All eight destinations stay reachable on a short window: the link list scrolls while
        // the brand and the state card stay fixed.
        var nav = Ui.VStack(1);
        string? currentGroup = null;
        bool firstSection = true;
        foreach (int sectionIndex in NavOrder)
        {
            if (!string.Equals(currentGroup, Sections[sectionIndex].Group, StringComparison.Ordinal))
            {
                currentGroup = Sections[sectionIndex].Group;
                var label = Ui.Overline(currentGroup);
                label.Margin = new Thickness(10, firstSection ? 0 : 12, 0, 4);
                nav.Children.Add(label);
            }

            firstSection = false;
            int target = sectionIndex;
            var rail = new Border();
            rail.Classes.Add("rail");
            rail.Margin = new Thickness(0, 0, 9, 0);

            var itemRow = Ui.HStack(0);
            itemRow.VerticalAlignment = VerticalAlignment.Center;
            itemRow.Children.Add(rail);
            itemRow.Children.Add(Icons.Vector(Sections[sectionIndex].Icon, 15));
            var titleLabel = new TextBlock
            {
                Text = Sections[sectionIndex].Title,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(11, 0, 0, 0),
            };
            itemRow.Children.Add(titleLabel);

            int position = Array.IndexOf(NavOrder, sectionIndex) + 1;
            var button = new ToggleButton
            {
                Content = itemRow,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                VerticalContentAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 1),
                IsTabStop = true,
            };
            button.Classes.Add("nav");
            ToolTip.SetTip(button, $"{Sections[sectionIndex].Subtitle} (Ctrl+{position})");
            AutomationProperties.SetName(button, Sections[sectionIndex].Title);
            AutomationProperties.SetHelpText(button,
                $"{Sections[sectionIndex].Subtitle} (Ctrl+{position})");
            button.Click += (_, _) => Go(target);
            nav.Children.Add(button);
            _navButtons[sectionIndex] = button;
        }

        var statusBody = Ui.VStack(6);
        statusBody.Children.Add(Ui.Overline("TARGET"));
        var dotRow = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
        _statusDot = new Border
        {
            Width = 8,
            Height = 8,
            CornerRadius = new CornerRadius(4),
            Background = Ui.Brush("MutedBrush"),
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 5, 8, 0),
        };
        dotRow.Children.Add(_statusDot);
        _sideTargetPath = Ui.Mono("Not set", true);
        _sideTargetPath.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(_sideTargetPath, 1);
        dotRow.Children.Add(_sideTargetPath);
        statusBody.Children.Add(dotRow);

        _sideDeployment = Ui.Text("Vanilla", null, false, 12, FontWeight.SemiBold);
        statusBody.Children.Add(_sideDeployment);
        _sideProfile = Ui.Muted("Custom selection", true, 11);
        statusBody.Children.Add(_sideProfile);

        _statusCard = new Button
        {
            Content = statusBody,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Top,
            IsTabStop = true,
        };
        _statusCard.Classes.Add("status-card");
        ToolTip.SetTip(_statusCard, "Open Home for the current state");
        AutomationProperties.SetHelpText(_statusCard, "Open Home for the current state");
        _statusCard.Click += (_, _) => Go(Pages.Home);

        var grid = new Grid { RowDefinitions = new RowDefinitions("Auto,*,Auto") };
        grid.Children.Add(top);

        var navScroll = new ScrollViewer
        {
            Content = nav,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Margin = new Thickness(0, 2, 0, 4),
        };
        Grid.SetRow(navScroll, 1);
        grid.Children.Add(navScroll);

        var bottom = Ui.VStack(10);
        bottom.Children.Add(_statusCard);
        Grid.SetRow(bottom, 2);
        grid.Children.Add(bottom);

        return Ui.Panel(grid, "sidebar", new Thickness(15));
    }

    private Control BuildHeader()
    {
        var titles = Ui.VStack(2);
        _pageTitle = Ui.Text(Sections[0].Title, "h1", true);
        _subtitleText = Ui.Muted(Sections[0].Subtitle, true, 12);
        titles.Children.Add(_pageTitle);
        titles.Children.Add(_subtitleText);

        // Command bar entry point.
        var searchHint = Ui.HStack(8);
        searchHint.VerticalAlignment = VerticalAlignment.Center;
        searchHint.Children.Add(Icons.Vector(Icons.Search, 14, Ui.Brush("MutedBrush")));
        searchHint.Children.Add(Ui.Muted("Jump to…", false, 12));
        searchHint.Children.Add(Ui.KeyCap("Ctrl K"));

        var searchButton = new Button
        {
            Content = searchHint,
            HorizontalContentAlignment = HorizontalAlignment.Left,
            MinWidth = 150,
            IsTabStop = true,
        };
        searchButton.Classes.Add("ghost");
        ToolTip.SetTip(searchButton, "Search pages and mods (Ctrl+K)");
        AutomationProperties.SetName(searchButton, "Open command palette");
        AutomationProperties.SetHelpText(searchButton, "Search pages and mods. Shortcut Ctrl+K.");
        searchButton.Click += (_, _) => Ui.RunGuarded(searchButton, "Command palette", ShowCommandPaletteAsync);

        _undoPill = new Button { IsVisible = false, IsTabStop = true };
        _undoPill.Classes.Add("soft");
        _undoPill.Classes.Add("chip");
        _undoPill.Click += (_, _) => Ui.RunGuarded(_undoPill, "Undo last action", UndoLastAsync);

        Button deploy = Ui.BusyBtn("Deploy enabled", LoadAllAsync, "soft",
            "Deploy every enabled mod in load order (Ctrl+D).", Icons.Deploy);
        Button add = Ui.BusyBtn("Add mods", ShowAddModsAsync, "primary",
            "Import a package, fetch a download link, or build a mod from your own files.", Icons.Import);

        var actions = Ui.HStack(8);
        actions.VerticalAlignment = VerticalAlignment.Center;
        actions.HorizontalAlignment = HorizontalAlignment.Right;
        actions.Children.Add(searchButton);
        actions.Children.Add(_undoPill);
        actions.Children.Add(deploy);
        actions.Children.Add(add);

        _statusPill = Ui.StatusPill("VANILLA", "neutral");
        _statusDetail = Ui.Muted("", true, 11);
        _statusDetail.VerticalAlignment = VerticalAlignment.Center;
        _statusDetail.TextTrimming = TextTrimming.CharacterEllipsis;
        _statusDetail.MaxWidth = 520;
        var statusStrip = Ui.HStack(10);
        statusStrip.VerticalAlignment = VerticalAlignment.Center;
        statusStrip.Children.Add(_statusPill);
        statusStrip.Children.Add(_statusDetail);

        var busyBody = Ui.HStack(8);
        busyBody.VerticalAlignment = VerticalAlignment.Center;
        _busyBar = new ProgressBar
        {
            IsIndeterminate = true,
            Width = 64,
            Height = 4,
            MinHeight = 4,
            VerticalAlignment = VerticalAlignment.Center,
        };
        busyBody.Children.Add(_busyBar);
        _busyText = Ui.Muted("Working…", false, 11);
        _busyText.VerticalAlignment = VerticalAlignment.Center;
        busyBody.Children.Add(_busyText);
        _busyPill = new Border
        {
            Child = busyBody,
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(12, 7),
            BorderThickness = new Thickness(1),
            Background = Ui.Brush("AccentSoftBrush"),
            BorderBrush = Ui.Brush("AccentLineBrush"),
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Right,
            IsVisible = false,
        };
        AutomationProperties.SetLiveSetting(_busyPill, AutomationLiveSetting.Polite);

        var grid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            RowDefinitions = new RowDefinitions("Auto,Auto,Auto"),
        };
        grid.Children.Add(titles);
        Grid.SetColumn(actions, 1);
        grid.Children.Add(actions);

        Grid.SetRow(statusStrip, 1);
        grid.Children.Add(statusStrip);
        Grid.SetRow(_busyPill, 1);
        Grid.SetColumn(_busyPill, 1);
        grid.Children.Add(_busyPill);

        var rule = Ui.Rule(12, 12);
        Grid.SetRow(rule, 2);
        Grid.SetColumnSpan(rule, 2);
        grid.Children.Add(rule);
        return grid;
    }

    // -------------------------------------------------------------- tab pages
    private Control BuildTabbed(
        int pageIndex,
        int selected,
        params (string Label, Func<Control> Build, Action Refresh)[] tabs)
    {
        int start = Math.Clamp(selected, 0, tabs.Length - 1);
        TabPage? tabPage = null;
        var strip = new TabStrip(
            tabs.Select(tab => tab.Label).ToList(),
            start,
            index =>
            {
                if (tabPage is not null)
                {
                    SelectTab(tabPage, index);
                    PersistTab(pageIndex, index);
                }
            },
            $"{Sections[pageIndex].Title} tabs");
        var host = new ContentControl
        {
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Top,
        };
        tabPage = new TabPage
        {
            Strip = strip,
            Host = host,
            Tabs = tabs,
            Active = start,
        };
        tabPage.Cache[start] = tabs[start].Build();
        host.Content = tabPage.Cache[start];
        _tabPages[pageIndex] = tabPage;

        var root = new Grid { RowDefinitions = new RowDefinitions("Auto,*") };
        strip.Root.Margin = new Thickness(0, 0, 0, 2);
        root.Children.Add(strip.Root);
        Grid.SetRow(host, 1);
        root.Children.Add(host);
        return root;
    }

    private static void SelectTab(TabPage tabPage, int index)
    {
        int selected = Math.Clamp(index, 0, tabPage.Tabs.Length - 1);
        tabPage.Active = selected;
        if (!tabPage.Cache.TryGetValue(selected, out Control? content))
        {
            content = tabPage.Tabs[selected].Build();
            tabPage.Cache[selected] = content;
        }

        tabPage.Host.Content = content;
        tabPage.Strip.Select(selected, notify: false);
        tabPage.Tabs[selected].Refresh();
    }

    private void PersistTab(int pageIndex, int index)
    {
        if (pageIndex == Pages.Library)
        {
            Settings.LibraryTab = index == Tabs.LibraryFiles ? "Files" : "Library";
            _services.Settings.Save();
        }
    }

    private int LibraryStartTab() =>
        string.Equals(Settings.LibraryTab, "Files", StringComparison.OrdinalIgnoreCase)
            ? Tabs.LibraryFiles
            : Tabs.LibraryMods;

    private Control BuildHomePage() => BuildTabbed(
        Pages.Home,
        0,
        ("Overview", BuildOverviewPage, RefreshOverview),
        ("Health", BuildHealthPage, RefreshHealth));

    private Control BuildLibraryHost() => BuildTabbed(
        Pages.Library,
        LibraryStartTab(),
        ("Library", BuildLibraryPage, RefreshLibrary),
        ("Files", BuildAssetsPage, RefreshAssets));

    private Control BuildProfilesHost() => BuildTabbed(
        Pages.Profiles,
        0,
        ("Profiles", BuildProfilesPage, RefreshProfiles),
        ("Collections", BuildCollectionsTab, RefreshCollections));

    private Control BuildTargetHost() => BuildTabbed(
        Pages.Target,
        0,
        ("Folder", BuildTargetFolderTab, RefreshTargetFolder),
        ("Snapshots & backups", BuildTargetSnapshotsTab, RefreshTargetSnapshots),
        ("Scripts", BuildTargetScriptsTab, RefreshTargetScripts),
        ("Containers", BuildTargetContainersTab, RefreshTargetContainers));

    private Control BuildActivityHost() => BuildTabbed(
        Pages.Activity,
        0,
        ("History", BuildHistoryPage, RefreshHistory),
        ("Recycle bin", BuildTrashPage, RefreshTrashPage));

    private bool IsActiveTab(int pageIndex, int tabIndex) =>
        _tabPages.TryGetValue(pageIndex, out TabPage? tabPage) && tabPage.Active == tabIndex;

    private void RefreshTabbed(int pageIndex)
    {
        if (_tabPages.TryGetValue(pageIndex, out TabPage? tabPage))
        {
            tabPage.Tabs[tabPage.Active].Refresh();
        }
    }

    // -------------------------------------------------------------- shortcuts
    private void SetupShortcuts()
    {
        AddHandler(KeyDownEvent, OnGlobalKeyDown, RoutingStrategies.Tunnel);
    }

    private async void OnGlobalKeyDown(object? sender, KeyEventArgs args)
    {
        try
        {
            await HandleGlobalKeyAsync(args);
        }
        catch (Exception exception)
        {
            // An async void handler must never let an exception crash the app.
            NotifyError("Keyboard shortcut", exception);
        }
    }

    private async Task HandleGlobalKeyAsync(KeyEventArgs args)
    {
        bool control = args.KeyModifiers.HasFlag(KeyModifiers.Control);
        if (control && args.Key == Key.K)
        {
            args.Handled = true;
            await ShowCommandPaletteAsync();
            return;
        }

        if (control && args.Key == Key.F)
        {
            args.Handled = true;
            FocusCurrentSearch();
            return;
        }

        if (control && args.Key == Key.D)
        {
            args.Handled = true;
            await LoadAllAsync();
            return;
        }

        // One-step undo for the last reversible action. Never steal Ctrl+Z from a focused text
        // editor (it has its own undo); no-op when there is nothing reversible to undo.
        bool editingText = args.Source is TextBox { IsReadOnly: false } or NumericUpDown;
        if (control && args.Key == Key.Z && _viewModel.UndoLabel is not null && !editingText)
        {
            args.Handled = true;
            await UndoLastAsync();
            return;
        }

        if (control)
        {
            int digit = (int)args.Key - (int)Key.D1;
            if (digit >= 0 && digit < NavOrder.Length)
            {
                args.Handled = true;
                Go(NavOrder[digit]);
                return;
            }
        }

        if (args.Key == Key.F1
            || (!editingText && args.Key == Key.OemQuestion && args.KeyModifiers.HasFlag(KeyModifiers.Shift)))
        {
            args.Handled = true;
            await ShowShortcutSheetAsync();
            return;
        }

        if (args.Key == Key.F5)
        {
            args.Handled = true;
            RefreshAll();
            Notify("Workspace refreshed.", "info", seconds: 2.5);
        }
    }

    private void FocusCurrentSearch()
    {
        if (_pageIndex == Pages.Library && IsActiveTab(Pages.Library, Tabs.LibraryMods))
        {
            _search?.Focus();
            return;
        }

        if (_pageIndex == Pages.Activity && IsActiveTab(Pages.Activity, Tabs.ActivityHistory))
        {
            _historySearch?.Focus();
            return;
        }

        GoTab(Pages.Library, Tabs.LibraryMods);
        Dispatcher.UIThread.Post(() => _search?.Focus(), DispatcherPriority.Input);
    }

    private async Task ShowShortcutSheetAsync()
    {
        Window dialog = CreateStudioWindow("Keyboard shortcuts", 560, out StackPanel body);
        body.Children.Add(Ui.Muted(
            "These shortcuts work anywhere in the window except while typing in a text box.",
            true, 11.5));

        var rows = Ui.VStack(8);
        foreach (var (keys, label) in new[]
        {
            ("Ctrl K", "Open the command palette"),
            ("Ctrl F", "Search the current list (Library by default)"),
            ("Ctrl D", "Deploy every enabled mod"),
            ("Ctrl Z", "Undo the last reversible action (skipped while typing)"),
            ("Ctrl 1…8", "Jump to a destination in sidebar order"),
            ("F5", "Refresh workspace data"),
            ("F1 or ?", "Open this shortcut sheet"),
            ("Esc", "Close dialogs, the palette and this sheet"),
            ("Enter", "Activate the focused card or primary action"),
            ("Space", "Toggle enable or selection on the focused row"),
        })
        {
            rows.Children.Add(Ui.ShortcutHint(keys, label));
        }

        body.Children.Add(Ui.Inset(rows, new Thickness(14)));
        var close = Ui.Btn("Close", dialog.Close, "primary");
        close.HorizontalAlignment = HorizontalAlignment.Right;
        body.Children.Add(close);

        dialog.KeyDown += (_, args) =>
        {
            if (args.Key == Key.Escape)
            {
                args.Handled = true;
                dialog.Close();
            }
        };
        dialog.Opened += (_, _) => close.Focus();
        await dialog.ShowDialog(this);
    }

    private void SetupDragDrop()
    {
        AddHandler(DragDrop.DragOverEvent, (_, args) =>
        {
            args.DragEffects = args.DataTransfer.Contains(DataFormat.File)
                ? DragDropEffects.Copy
                : DragDropEffects.None;
        });

        AddHandler(DragDrop.DropEvent, async (_, args) =>
        {
            try
            {
                var items = args.DataTransfer.TryGetFiles();
                if (items is null || items.Length == 0)
                {
                    return;
                }

                var paths = items.Select(item => item.TryGetLocalPath()).OfType<string>().ToList();
                if (paths.Count > 0)
                {
                    await ImportPathsAsync(paths);
                }
            }
            catch (Exception exception)
            {
                NotifyError("Drop import", exception);
            }
        });
    }

    // ------------------------------------------------------- shell state/status
    private GameState ComputeGameState()
    {
        string target = Settings.TargetPath.Trim();
        bool targetExists = target.Length > 0 && Directory.Exists(target);
        bool targetAllowed = false;
        if (targetExists)
        {
            try
            {
                targetAllowed = TargetGuard.CheckFolder(target).Allowed;
            }
            catch (Exception exception)
            {
                AppLog.Warn("Target folder check failed: " + exception.Message);
            }
        }

        var mods = _viewModel.Mods;
        int deployed = mods.Count(mod => mod.Installed);
        int enabled = mods.Count(mod => mod.Enabled);
        int missingArchives = mods.Count(mod => !File.Exists(Path.Combine(_services.ModsDir, mod.Package)));
        int conflicts = 0;
        try
        {
            conflicts = _viewModel.Conflicts().Count;
        }
        catch (Exception exception)
        {
            AppLog.Warn("Conflict count failed: " + exception.Message);
        }

        bool driftReady = string.Equals(_shellDriftPath, target, StringComparison.OrdinalIgnoreCase);
        int driftedMods = driftReady ? _shellDriftMods : 0;
        int driftedFiles = driftReady ? _shellDriftFiles : 0;
        int missingDependencies = driftReady ? _shellMissingDeps : 0;

        int lowSpace = 0;
        if (targetExists)
        {
            try
            {
                string? volume = Path.GetPathRoot(Path.GetFullPath(target));
                if (volume is not null)
                {
                    var drive = new DriveInfo(volume);
                    if (drive.IsReady && drive.AvailableFreeSpace < 2L * 1024 * 1024 * 1024)
                    {
                        lowSpace = 1;
                    }
                }
            }
            catch (Exception exception) when (exception is ArgumentException or IOException or UnauthorizedAccessException)
            {
                AppLog.Warn("Free-space check skipped: " + exception.Message);
            }
        }

        string gameFolder = Settings.GamePath.Trim();
        if (gameFolder.Length == 0)
        {
            gameFolder = target;
        }

        bool hasGameFolder = gameFolder.Length > 0 && Directory.Exists(gameFolder);
        bool gameDetected = false;
        bool gameRunning = false;
        bool loaderInstalled = false;
        bool loaderValid = false;
        bool probe = false;
        bool safeMode = false;
        if (hasGameFolder)
        {
            try
            {
                AsiLoaderStatus status = _viewModel.GameLoaderStatus(gameFolder);
                gameDetected = status.GameDetected;
                gameRunning = _viewModel.GameRunning(gameFolder);
                loaderInstalled = status.LoaderPresent;
                loaderValid = status.LoaderMatches;
                probe = status.ProbeMode;
                safeMode = _viewModel.GameConfig(gameFolder).SafeMode;
            }
            catch (Exception exception)
            {
                AppLog.Warn("Game status check failed: " + exception.Message);
            }
        }

        var profileNames = _viewModel.Profiles().Select(profile => profile.Name).ToList();
        var inputs = new GameStateInputs(
            TargetPath: target,
            TargetExists: targetExists,
            TargetAllowed: targetAllowed,
            AppliedProfile: Settings.AppliedProfile,
            ModCount: mods.Count,
            EnabledCount: enabled,
            DeployedCount: deployed,
            DriftedCount: driftedMods,
            MissingArchiveCount: missingArchives,
            UnresolvedConflictCount: conflicts,
            MissingDependencyCount: missingDependencies,
            LowSpaceCount: lowSpace,
            HasGameFolder: hasGameFolder,
            GameDetected: gameDetected,
            GameRunning: gameRunning,
            LoaderInstalled: loaderInstalled,
            LoaderValid: loaderValid,
            LoaderProbeMode: probe,
            LoaderSafeMode: safeMode,
            ProfileNames: profileNames);
        if (driftedFiles < 0)
        {
            driftedFiles = 0;
        }

        return GameState.From(inputs);
    }

    internal void RefreshShellState()
    {
        if (_statusPill is null)
        {
            return;
        }

        GameState state = ComputeGameState();
        Ui.SetStatusPill(_statusPill, state.StatusText, state.StatusTone);
        _statusDetail.Text = $"{state.DeploymentText} · {state.TargetText}";

        string target = Settings.TargetPath.Trim();
        bool targetExists = target.Length > 0 && Directory.Exists(target);
        _sideTargetPath.Text = target.Length == 0 ? "Not set" : targetExists ? target : "Folder missing";
        _sideDeployment.Text = state.Deployment switch
        {
            DeploymentState.Modded => "Modded",
            DeploymentState.NeedsAttention => "Needs attention",
            _ => "Vanilla",
        };
        _sideProfile.Text = state.Profile == GameState.CustomSelection
            ? "Custom selection"
            : $"Profile: {state.Profile}";
        _statusDot.Background = Ui.Brush(targetExists ? "GoodBrush" : "MutedBrush");
        AutomationProperties.SetName(_statusCard,
            $"{state.TargetText}. {state.DeploymentText}. {state.ProfileText}. Open Home.");
        AutomationProperties.SetHelpText(_statusCard, "Open Home for the current state");

        string? undoLabel = _viewModel.UndoLabel;
        _undoPill.IsVisible = undoLabel is not null;
        if (undoLabel is not null)
        {
            _undoPill.Content = "Undo";
            ToolTip.SetTip(_undoPill, "Undo: " + undoLabel);
            AutomationProperties.SetName(_undoPill, "Undo " + undoLabel);
            AutomationProperties.SetHelpText(_undoPill, "Undo the last reversible action. Shortcut Ctrl+Z.");
        }
    }

    private void KickShellDriftScan()
    {
        if (_shellDriftScanning)
        {
            return;
        }

        _ = RunShellDriftScanAsync();
    }

    private async Task RunShellDriftScanAsync()
    {
        _shellDriftScanning = true;
        try
        {
            string target = Settings.TargetPath.Trim();
            var installedIds = _viewModel.Mods.Where(mod => mod.Installed).Select(mod => mod.Id).ToList();
            var enabledIds = _viewModel.Mods.Where(mod => mod.Enabled).Select(mod => mod.Id).ToList();
            var result = await Task.Run(() =>
            {
                int driftedMods = 0;
                int driftedFiles = 0;
                int missingDeps = 0;
                if (target.Length > 0 && Directory.Exists(target))
                {
                    foreach (string id in installedIds)
                    {
                        ModRecord? record = _viewModel.Get(id);
                        if (record is null)
                        {
                            continue;
                        }

                        try
                        {
                            BaselineDrift drift = _viewModel.BaselineDrift(record, target);
                            if (drift.IsDrifted)
                            {
                                driftedMods++;
                                driftedFiles += drift.Files.Count;
                            }
                        }
                        catch (Exception exception)
                        {
                            AppLog.Warn($"Drift scan skipped for '{record.Name}': {exception.Message}");
                        }
                    }
                }

                foreach (string id in enabledIds)
                {
                    ModRecord? record = _viewModel.Get(id);
                    if (record is null)
                    {
                        continue;
                    }

                    try
                    {
                        missingDeps += _viewModel.RequirementWarnings(record).Count;
                    }
                    catch (Exception exception)
                    {
                        AppLog.Warn($"Requirement scan skipped for '{record.Name}': {exception.Message}");
                    }
                }

                return (driftedMods, driftedFiles, missingDeps);
            });

            _shellDriftMods = result.driftedMods;
            _shellDriftFiles = result.driftedFiles;
            _shellMissingDeps = result.missingDeps;
            _shellDriftPath = target;
            RefreshShellState();
        }
        catch (Exception exception)
        {
            AppLog.Warn("Shell status scan failed: " + exception.Message);
        }
        finally
        {
            _shellDriftScanning = false;
        }
    }

    // ------------------------------------------------------------- busy indicator
    private void BeginBusy(string message)
    {
        _busyCount++;
        _busyText.Text = message;
        _busyBar.IsIndeterminate = true;
        _busyBar.Value = 0;
        _busyPill.IsVisible = true;
        AutomationProperties.SetName(_busyPill, message);
        Cursor = new Cursor(StandardCursorType.Wait);
    }

    private void EndBusy()
    {
        _busyCount = Math.Max(0, _busyCount - 1);
        if (_busyCount > 0 || _busyPill is null)
        {
            return;
        }

        _busyPill.IsVisible = false;
        _busyBar.IsIndeterminate = true;
        _busyBar.Value = 0;
        Cursor = new Cursor(StandardCursorType.Arrow);
    }

    // ------------------------------------------------------------ navigation
    private void Go(int index)
    {
        if (index < 0 || index >= Pages.Count)
        {
            return;
        }

        if (!_pages.TryGetValue(index, out Control? page))
        {
            if (!_pageBuilders.TryGetValue(index, out Func<Control>? buildPage))
            {
                return;
            }

            page = buildPage();
            _pages[index] = page;
        }

        bool changed = _pageIndex != index;
        _pageIndex = index;
        _pageHost.Content = page;
        foreach (var (sectionIndex, button) in _navButtons)
        {
            button.IsChecked = sectionIndex == index;
        }

        _pageTitle.Text = Sections[index].Title;
        _subtitleText.Text = Sections[index].Subtitle;

        if (changed)
        {
            AnimatePage(page);
        }

        RefreshPage(index);
        RefreshShellState();
        KickShellDriftScan();

        if (Settings.RememberLastPage && Settings.LastPage != index)
        {
            Settings.LastPage = index;
            _services.Settings.Save();
        }
    }

    private void GoTab(int pageIndex, int tabIndex)
    {
        Go(pageIndex);
        if (_tabPages.TryGetValue(pageIndex, out TabPage? tabPage))
        {
            SelectTab(tabPage, tabIndex);
            PersistTab(pageIndex, tabIndex);
        }
    }

    private void RefreshPage(int pageIndex)
    {
        switch (pageIndex)
        {
            case Pages.Home:
            case Pages.Library:
            case Pages.Profiles:
            case Pages.Game:
            case Pages.Target:
            case Pages.Activity:
                RefreshTabbed(pageIndex);
                break;
            case Pages.LoadOrder:
                RefreshOrder();
                break;
            case Pages.Settings:
                RefreshSettings();
                break;
        }
    }

    private static void AnimatePage(Control page)
    {
        page.Transitions = new Transitions
        {
            new DoubleTransition
            {
                Property = OpacityProperty,
                Duration = TimeSpan.FromMilliseconds(160),
                Easing = new CubicEaseOut(),
            },
        };
        page.Opacity = 0;
        Dispatcher.UIThread.Post(() => page.Opacity = 1, DispatcherPriority.Background);
    }

    // ------------------------------------------------------------- refresh
    private void RefreshAll()
    {
        // Any library or deployment change can change drift; the Health tab rescans when shown.
        _healthDirty = true;
        foreach (int index in _pages.Keys.OrderBy(index => index).ToList())
        {
            RefreshPage(index);
        }

        RefreshShellState();
        KickShellDriftScan();
    }

    private void SelectMod(string modId)
    {
        _selectedModId = modId;
        if (_pageIndex == Pages.Library && IsActiveTab(Pages.Library, Tabs.LibraryMods))
        {
            RefreshLibrary();
        }
        else
        {
            GoTab(Pages.Library, Tabs.LibraryMods);
        }
    }

    internal static T Spaced<T>(T control, double right = 10, double bottom = 6) where T : Control
    {
        control.Margin = new Thickness(0, 0, right, bottom);
        return control;
    }

    internal static (Border Card, StackPanel Body) SectionCard(string title, string? subtitle = null)
    {
        var body = Ui.VStack(12);
        body.Children.Add(Ui.SectionHeader(title, subtitle));
        var card = Ui.Panel(body, "panel");
        return (card, body);
    }

    /// <summary>
    /// A page scroller whose bottom breathing room lives inside the scrolled content. Padding on the
    /// ScrollViewer itself is not part of the scrollable extent, which is what used to clip the last
    /// card so it could never be scrolled fully into view.
    /// </summary>
    internal static ScrollViewer PageScroller(Control content)
    {
        var host = new Border
        {
            Child = content,
            Padding = new Thickness(0, 14, 10, 34),
        };

        return new ScrollViewer
        {
            Content = host,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        };
    }

    internal void ApplyDensity()
    {
        RootGrid.Classes.Set("compact", string.Equals(Settings.Density, "Compact", StringComparison.OrdinalIgnoreCase));
    }

    private void ToggleDensity()
    {
        Settings.Density = string.Equals(Settings.Density, "Compact", StringComparison.OrdinalIgnoreCase)
            ? "Comfortable"
            : "Compact";
        _services.Settings.Save();
        ApplyDensity();
        if (_pages.ContainsKey(Pages.Settings))
        {
            RefreshSettings();
        }
    }
}
