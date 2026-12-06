using System;
using System.Collections.Generic;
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
using Avalonia.VisualTree;
using ViModManager.Core;
using ViModManager.Models;
using ViModManager.ViewModels;

namespace ViModManager.Views;

public partial class MainWindow : Window
{
    private const string WorkspaceGroup = "WORKSPACE";
    private const string SetupGroup = "SETUP";
    private const string SafetyGroup = "SAFETY";
    private const string SystemGroup = "SYSTEM";

    private static readonly (string Title, string Subtitle, string Icon, string Group)[] Sections =
    {
        ("Overview", "Status", Icons.Overview, WorkspaceGroup),
        ("Library", "Packages", Icons.Library, WorkspaceGroup),
        ("Load order", "Priority", Icons.Order, WorkspaceGroup),
        ("Profiles", "Setups", Icons.Profiles, SetupGroup),
        ("Target folder", "Deploy folder", Icons.Target, SetupGroup),
        ("History", "Activity log", Icons.History, SafetyGroup),
        ("Settings", "Preferences", Icons.Settings, SystemGroup),
        ("Assets", "Package files", Icons.Assets, WorkspaceGroup),
        ("Health", "Checks & repair", Icons.Health, SafetyGroup),
        ("Recycle bin", "Recover deleted", Icons.Trash, SafetyGroup),
    };

    /// <summary>Display order of the sidebar; page indices stay stable so links never drift.</summary>
    private static readonly int[] NavOrder = { 0, 1, 7, 2, 3, 4, 8, 9, 5, 6 };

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
    private readonly Dictionary<Control, double> _baseFontSizes = new();
    private readonly Dictionary<Control, double> _baseLineHeights = new();
    private readonly Queue<string> _protocolLinks = new();
    private FileSystemWatcher? _protocolWatcher;
    private bool _protocolImportRunning;
    private bool _windowReady;

    private ContentControl _pageHost = null!;
    private TextBlock _pageTitle = null!;
    private TextBlock _targetChip = null!;
    private Border _targetChipBorder = null!;
    private TextBlock _targetFolders = null!;
    private TextBlock _sideTargetPath = null!;
    private TextBlock _sideProfile = null!;
    private Border _statusDot = null!;
    private Border _busyPill = null!;
    private TextBlock _busyText = null!;
    private ProgressBar _busyBar = null!;
    private int _busyCount;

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

    public MainWindow(AppServices services)
    {
        _services = services;
        _viewModel = services.ViewModel;
        InitializeComponent();
        BuildUi();
        SetupProtocolLinks();
        SetupDragDrop();
        SetupShortcuts();
        ApplyDensity();
        RefreshSidebarProfile();
        Opened += (_, _) => ApplyFontScale();
        _pageIndex = ResolveStartPage();
        Go(_pageIndex);
    }

    private AppSettings Settings => _services.Settings.Current;

    // ------------------------------------------------------------- start page
    private int ResolveStartPage()
    {
        if (Settings.RememberLastPage)
        {
            return Math.Clamp(Settings.LastPage, 0, Sections.Length - 1);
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

        return 0;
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

        _pageBuilders[0] = BuildOverviewPage;
        _pageBuilders[1] = BuildLibraryPage;
        _pageBuilders[2] = BuildOrderPage;
        _pageBuilders[3] = BuildProfilesPage;
        _pageBuilders[4] = BuildTargetPage;
        _pageBuilders[5] = BuildHistoryPage;
        _pageBuilders[6] = BuildSettingsPage;
        _pageBuilders[7] = BuildAssetsPage;
        _pageBuilders[8] = BuildHealthPage;
        _pageBuilders[9] = BuildTrashPage;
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

        // Ten sections must stay reachable on a short window, so the link list scrolls while the
        // brand and the target card stay fixed.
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

            var button = new ToggleButton
            {
                Content = itemRow,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                VerticalContentAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 1),
            };
            button.Classes.Add("nav");
            ToolTip.SetTip(button, Sections[sectionIndex].Subtitle);
            AutomationProperties.SetName(button, Sections[sectionIndex].Title);
            AutomationProperties.SetHelpText(button,
                $"{Sections[sectionIndex].Subtitle} (Ctrl+{NavOrder.ToList().IndexOf(sectionIndex) + 1})");
            button.Click += (_, _) => Go(target);
            nav.Children.Add(button);
            _navButtons[sectionIndex] = button;
        }

        var statusBody = Ui.VStack(7);
        statusBody.Children.Add(Ui.Overline("TARGET"));
        var dotRow = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
        _statusDot = new Border
        {
            Width = 8,
            Height = 8,
            CornerRadius = new CornerRadius(4),
            Background = Ui.Brush("MutedBrush"),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 0),
        };
        dotRow.Children.Add(_statusDot);
        _sideTargetPath = Ui.Mono("Not set", true);
        _sideTargetPath.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(_sideTargetPath, 1);
        dotRow.Children.Add(_sideTargetPath);
        statusBody.Children.Add(dotRow);
        _sideProfile = Ui.Muted("No profile applied", true, 11);
        statusBody.Children.Add(_sideProfile);

        var statusCard = Ui.Inset(statusBody, new Thickness(14));
        statusCard.Cursor = new Cursor(StandardCursorType.Hand);
        ToolTip.SetTip(statusCard, "Open the target folder page");
        statusCard.PointerPressed += (_, _) => Go(4);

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
        bottom.Children.Add(statusCard);
        Grid.SetRow(bottom, 2);
        grid.Children.Add(bottom);

        return Ui.Panel(grid, "sidebar", new Thickness(15));
    }

    private Control BuildHeader()
    {
        var titles = Ui.VStack(0);
        _pageTitle = Ui.Text(Sections[0].Title, "h1", true);
        _pageTitle.VerticalAlignment = VerticalAlignment.Center;
        titles.Children.Add(_pageTitle);

        // Command bar entry point.
        var searchHint = Ui.HStack(8);
        searchHint.VerticalAlignment = VerticalAlignment.Center;
        searchHint.Children.Add(Icons.Vector(Icons.Search, 14, Ui.Brush("MutedBrush")));
        searchHint.Children.Add(Ui.Muted("Jump to…", false, 12));
        var keyCap = new Border
        {
            Child = Ui.Mono("Ctrl K"),
            Padding = new Thickness(6, 2),
            CornerRadius = new CornerRadius(6),
            Background = Ui.Brush("InsetBrush"),
            BorderBrush = Ui.Brush("LineStrongBrush"),
            BorderThickness = new Thickness(1),
            Margin = new Thickness(10, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        searchHint.Children.Add(keyCap);

        var searchButton = new Button
        {
            Content = searchHint,
            HorizontalContentAlignment = HorizontalAlignment.Left,
            MinWidth = 168,
        };
        searchButton.Classes.Add("ghost");
        ToolTip.SetTip(searchButton, "Search pages and packages (Ctrl+K)");
        searchButton.Click += (_, _) => _ = ShowCommandPaletteAsync();

        _targetChip = new TextBlock
        {
            Text = "NO TARGET",
            Foreground = Ui.Brush("MutedBrush"),
            FontFamily = new FontFamily("Cascadia Mono, Consolas, Menlo, monospace"),
            FontSize = 10.5,
            LineHeight = 15,
            FontWeight = FontWeight.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _targetChipBorder = new Border
        {
            Child = _targetChip,
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(12, 7),
            BorderThickness = new Thickness(1),
            Background = Ui.Brush("PanelBrush"),
            BorderBrush = Ui.Brush("LineStrongBrush"),
            VerticalAlignment = VerticalAlignment.Center,
            Cursor = new Cursor(StandardCursorType.Hand),
        };
        ToolTip.SetTip(_targetChipBorder, "Open the target folder page");
        _targetChipBorder.PointerPressed += (_, _) => Go(4);

        Button deploy = Ui.BusyBtn("Deploy all", LoadAllAsync, "soft", "Deploy every enabled package in load order (Ctrl+D).");
        Button add = Ui.BusyBtn("Add mods", ShowAddModsAsync, "primary",
            "Import a package, fetch a direct download link, or build a mod from your own files.", Icons.Import);

        var busyBody = Ui.HStack(8);
        busyBody.VerticalAlignment = VerticalAlignment.Center;
        _busyBar = new ProgressBar
        {
            IsIndeterminate = true,
            Width = 48,
            Height = 4,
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
            IsVisible = false,
        };

        var actions = Ui.HStack(9);
        actions.VerticalAlignment = VerticalAlignment.Center;
        actions.HorizontalAlignment = HorizontalAlignment.Right;
        actions.Children.Add(_busyPill);
        actions.Children.Add(searchButton);
        actions.Children.Add(_targetChipBorder);
        actions.Children.Add(deploy);
        actions.Children.Add(add);

        var grid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            RowDefinitions = new RowDefinitions("Auto,Auto"),
        };
        grid.Children.Add(titles);
        Grid.SetColumn(actions, 1);
        grid.Children.Add(actions);

        var rule = Ui.Rule(14, 12);
        Grid.SetRow(rule, 1);
        Grid.SetColumnSpan(rule, 2);
        grid.Children.Add(rule);
        return grid;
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
            AppLog.Error("A keyboard shortcut failed.", exception);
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
            Go(1);
            Dispatcher.UIThread.Post(() => _search?.Focus(), DispatcherPriority.Input);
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
        bool editingText = args.Source is TextBox;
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

        if (args.Key == Key.F5)
        {
            // F5 refreshes; Ctrl+D / Ctrl+Shift+D trigger deployment. Matches accessibility expectation.
            args.Handled = true;
            RefreshAll();
        }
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
        });
    }

    private void BeginBusy(string message)
    {
        _busyCount++;
        _busyText.Text = message;
        _busyBar.IsIndeterminate = true;
        _busyBar.Value = 0;
        _busyPill.IsVisible = true;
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
        if (index < 0 || index >= Sections.Length)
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

        _pageIndex = index;
        _pageHost.Content = page;
        foreach (var (sectionIndex, button) in _navButtons)
        {
            button.IsChecked = sectionIndex == index;
        }

        _pageTitle.Text = Sections[index].Title;

        AnimatePage(page);
        RefreshTarget();

        switch (index)
        {
            case 0:
                RefreshOverview();
                break;
            case 1:
                RefreshLibrary();
                break;
            case 2:
                RefreshOrder();
                break;
            case 3:
                RefreshProfiles();
                break;
            case 5:
                RefreshHistory();
                break;
            case 6:
                RefreshSettings();
                break;
            case 7:
                RefreshAssets();
                break;
            case 8:
                RefreshHealth();
                break;
            case 9:
                RefreshTrashPage();
                break;
        }

        if (Settings.RememberLastPage && Settings.LastPage != index)
        {
            Settings.LastPage = index;
            _services.Settings.Save();
        }

        if (IsLoaded)
        {
            Dispatcher.UIThread.Post(ApplyFontScale, DispatcherPriority.Render);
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
        // Any library or deployment change can change drift; the Health page rescans when shown.
        _healthDirty = true;
        if (_pages.ContainsKey(0)) RefreshOverview();
        if (_pages.ContainsKey(1)) RefreshLibrary();
        if (_pages.ContainsKey(2)) RefreshOrder();
        if (_pages.ContainsKey(3)) RefreshProfiles();
        if (_pages.ContainsKey(5)) RefreshHistory();
        if (_pages.ContainsKey(6)) RefreshSettings();
        if (_pages.ContainsKey(7)) RefreshAssets();
        if (_pages.ContainsKey(8)) RefreshHealth();
        if (_pages.ContainsKey(9)) RefreshTrashPage();
        RefreshTarget();
        RefreshSidebarProfile();
        Dispatcher.UIThread.Post(ApplyFontScale, DispatcherPriority.Render);
    }

    private void SelectMod(string modId)
    {
        _selectedModId = modId;
        if (_pageIndex == 1)
        {
            RefreshLibrary();
        }
        else
        {
            Go(1);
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
        if (_pages.ContainsKey(6))
        {
            RefreshSettings();
        }
    }

    internal void ApplyFontScale()
    {
        double scale = Math.Clamp(Settings.FontSize, 10, 16) / 13d;
        var controls = new List<Control>();
        var pending = new Stack<Visual>();
        pending.Push(RootGrid);

        while (pending.Count > 0)
        {
            Visual visual = pending.Pop();
            if (visual is Control control)
            {
                controls.Add(control);
            }

            foreach (Visual child in visual.GetVisualChildren())
            {
                pending.Push(child);
            }
        }

        foreach (Control control in controls)
        {
            if (TryGetFontSize(control, out double size) && !_baseFontSizes.ContainsKey(control))
            {
                _baseFontSizes.Add(control, size);
            }

            // Line height must scale with the font, otherwise descenders are clipped as text grows.
            if (control is TextBlock block && !double.IsNaN(block.LineHeight)
                && !_baseLineHeights.ContainsKey(control))
            {
                _baseLineHeights.Add(control, block.LineHeight);
            }
        }

        foreach (Control control in controls)
        {
            if (_baseFontSizes.TryGetValue(control, out double size))
            {
                SetFontSize(control, size * scale);
            }

            if (control is TextBlock block && _baseLineHeights.TryGetValue(control, out double lineHeight))
            {
                block.LineHeight = lineHeight * scale;
            }
        }
    }

    private static bool TryGetFontSize(Control control, out double size)
    {
        switch (control)
        {
            case TextBlock textBlock:
                size = textBlock.FontSize;
                return true;
            case TemplatedControl templatedControl:
                size = templatedControl.FontSize;
                return true;
            default:
                size = 0;
                return false;
        }
    }

    private static void SetFontSize(Control control, double size)
    {
        switch (control)
        {
            case TextBlock textBlock:
                textBlock.FontSize = size;
                break;
            case TemplatedControl templatedControl:
                templatedControl.FontSize = size;
                break;
        }
    }
}
