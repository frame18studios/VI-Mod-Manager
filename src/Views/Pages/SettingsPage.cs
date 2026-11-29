using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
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
    private static readonly (string Key, string Label, string Help)[] ColorOptions =
    {
        ("accent", "Accent", "Primary buttons, active navigation, and highlights."),
        ("accent2", "Gradient end", "The second colour: gradients, glows, and the hero canvas."),
        ("background", "Background", "The deepest workspace backdrop."),
        ("surface", "Surface", "Sidebar and secondary surfaces."),
        ("panel", "Panels", "Cards, dialogs, and work surfaces."),
        ("text", "Main text", "Headings and primary copy."),
        ("muted", "Secondary text", "Subtitles, hints, and supporting copy."),
    };

    private static readonly (string Label, Func<MainWindow, Control> Build)[] SettingsTabs =
    {
        ("Appearance", window => window.BuildAppearanceTab()),
        ("Behaviour", window => window.BuildBehaviourTab()),
        ("Imports & downloads", window => window.BuildDownloadsTab()),
        ("Storage & advanced", window => window.BuildStorageTab()),
        ("About", window => window.BuildAboutTab()),
    };

    private readonly List<(ToggleSwitch Toggle, Func<AppSettings, bool> Get, Action<AppSettings, bool> Set)> _settingToggles = new();
    private readonly List<Button> _settingsTabButtons = new();
    private readonly Dictionary<string, Button> _densityButtons = new();
    private readonly Dictionary<int, Control> _settingsTabCache = new();

    private ContentControl _settingsTabBody = null!;
    private ToggleSwitch _gradientToggle = null!;
    private ComboBox _startPageCombo = null!;
    private TextBox _defaultAuthorBox = null!;
    private Slider _downloadLimit = null!;
    private TextBlock _downloadLimitLabel = null!;
    private StackPanel _recentLinksPanel = null!;
    private bool _suppressSettingEvents;
    private int _settingsTabIndex;

    // ================================================================ page

    private Control BuildSettingsPage()
    {
        var root = Ui.VStack(16);

        var strip = new Border
        {
            Padding = new Thickness(6),
            CornerRadius = new CornerRadius(14),
            Background = Ui.Brush("SurfaceBrush"),
            BorderBrush = Ui.Brush("LineBrush"),
            BorderThickness = new Thickness(1),
        };
        var tabRow = new WrapPanel();
        for (int index = 0; index < SettingsTabs.Length; index++)
        {
            int target = index;
            var button = new Button { Content = SettingsTabs[index].Label, Margin = new Thickness(0, 0, 4, 0) };
            button.Classes.Add("tab");
            button.Click += (_, _) => SelectSettingsTab(target);
            tabRow.Children.Add(button);
            _settingsTabButtons.Add(button);
        }

        strip.Child = tabRow;
        root.Children.Add(strip);

        _settingsTabBody = new ContentControl
        {
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Top,
        };
        root.Children.Add(_settingsTabBody);

        SelectSettingsTab(0);
        return PageScroller(root);
    }

    private void SelectSettingsTab(int index)
    {
        _settingsTabIndex = Math.Clamp(index, 0, SettingsTabs.Length - 1);
        for (int position = 0; position < _settingsTabButtons.Count; position++)
        {
            var button = _settingsTabButtons[position];
            bool active = position == _settingsTabIndex;
            button.Classes.Clear();
            Ui.AddClasses(button, active ? "tab selected" : "tab");
        }

        if (_settingsTabBody is null)
        {
            return;
        }

        if (!_settingsTabCache.TryGetValue(_settingsTabIndex, out Control? content))
        {
            content = SettingsTabs[_settingsTabIndex].Build(this);
            _settingsTabCache[_settingsTabIndex] = content;
        }

        _settingsTabBody.Content = content;
        RefreshSettings();
        Dispatcher.UIThread.Post(ApplyFontScale, Avalonia.Threading.DispatcherPriority.Render);
    }

    // ============================================================ appearance

    private Control BuildAppearanceTab()
    {
        var root = Ui.VStack(16);

        var (presetsCard, presetsBody) = SectionCard("Theme presets");
        _presetCards.Clear();
        var presetWrap = new WrapPanel();
        foreach (var preset in ThemeManager.Presets)
        {
            var card = BuildPresetCard(preset);
            card.Margin = new Thickness(0, 0, 12, 12);
            presetWrap.Children.Add(card);
            _presetCards[preset.Name] = card;
        }

        presetsBody.Children.Add(presetWrap);
        root.Children.Add(presetsCard);

        root.Children.Add(BuildPaletteCard());
        root.Children.Add(BuildShapeCard());
        return root;
    }

    private Border BuildPaletteCard()
    {
        var (card, body) = SectionCard("Colours");

        var layout = new Grid { ColumnDefinitions = new ColumnDefinitions("196,*") };

        var tokenList = Ui.VStack(6);
        foreach (var (key, label, _) in ColorOptions)
        {
            var swatch = new Border
            {
                Width = 22,
                Height = 22,
                CornerRadius = new CornerRadius(11),
                BorderThickness = new Thickness(2),
                BorderBrush = Ui.Brush("LineStrongBrush"),
                VerticalAlignment = VerticalAlignment.Center,
            };

            var content = Ui.HStack(10);
            content.VerticalAlignment = VerticalAlignment.Center;
            content.Children.Add(swatch);
            content.Children.Add(Ui.Text(label, null, false, 12.5, FontWeight.SemiBold));

            var button = new Button
            {
                Content = content,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                MinHeight = 42,
                Margin = new Thickness(0, 0, 10, 0),
            };
            button.Classes.Add("color-token");
            button.Click += (_, _) => SelectColorToken(key);
            tokenList.Children.Add(button);
            _colorRows[key] = (button, swatch);
        }

        layout.Children.Add(tokenList);

        var pickerLayout = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
        _colorWheel = new ColorWheelControl
        {
            Width = 208,
            Height = 208,
            Margin = new Thickness(0, 2, 20, 2),
            VerticalAlignment = VerticalAlignment.Center,
        };
        ToolTip.SetTip(_colorWheel, "Click the wheel to choose hue and saturation.");
        _colorWheel.ColorChanged += OnColorWheelChanged;
        pickerLayout.Children.Add(_colorWheel);

        var pickerControls = Ui.VStack(12);
        pickerControls.VerticalAlignment = VerticalAlignment.Center;

        var previewHeader = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        var tokenDetails = Ui.VStack(3);
        _colorTokenName = Ui.H2("Accent");
        _colorTokenHelp = Ui.Muted("Primary buttons, active navigation, and highlights.", true, 11);
        tokenDetails.Children.Add(_colorTokenName);
        tokenDetails.Children.Add(_colorTokenHelp);
        previewHeader.Children.Add(tokenDetails);

        _colorPreview = new Border
        {
            Width = 42,
            Height = 42,
            CornerRadius = new CornerRadius(21),
            BorderBrush = Ui.Brush("LineStrongBrush"),
            BorderThickness = new Thickness(2),
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(_colorPreview, 1);
        previewHeader.Children.Add(_colorPreview);
        pickerControls.Children.Add(previewHeader);

        var brightnessHeader = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        brightnessHeader.Children.Add(Ui.Text("Brightness", null, false, 12.5, FontWeight.SemiBold));
        var brightnessValue = Ui.Kicker("100%");
        Grid.SetColumn(brightnessValue, 1);
        brightnessHeader.Children.Add(brightnessValue);
        pickerControls.Children.Add(brightnessHeader);

        _colorBrightness = new Slider
        {
            Minimum = 0,
            Maximum = 1,
            TickFrequency = 0.05,
            IsSnapToTickEnabled = false,
            Value = 1,
        };
        _colorBrightness.PropertyChanged += (_, args) =>
        {
            if (args.Property == Slider.ValueProperty)
            {
                brightnessValue.Text = $"{Math.Round(_colorBrightness.Value * 100):0}%";
                if (!_suppressColorEvent)
                {
                    ApplySelectedColor(_colorWheel.GetColor(_colorBrightness.Value));
                }
            }
        };
        pickerControls.Children.Add(_colorBrightness);

        Grid.SetColumn(pickerControls, 1);
        pickerLayout.Children.Add(pickerControls);
        Grid.SetColumn(pickerLayout, 1);
        layout.Children.Add(pickerLayout);

        body.Children.Add(layout);
        return card;
    }

    private Border BuildShapeCard()
    {
        var (card, body) = SectionCard("Shape & spacing");

        body.Children.Add(Ui.Text("Corner style", null, false, 13, FontWeight.SemiBold));
        _cornerButtons.Clear();
        var cornerRow = new WrapPanel();
        foreach (string style in ThemeManager.CornerStyles)
        {
            var button = Ui.Btn(style, () => ApplyCornerStyle(style), "ghost chip");
            button.Margin = new Thickness(0, 0, 8, 6);
            cornerRow.Children.Add(button);
            _cornerButtons[style] = button;
        }

        body.Children.Add(cornerRow);

        body.Children.Add(Ui.Text("Spacing density", null, false, 13, FontWeight.SemiBold));
        _densityButtons.Clear();
        var densityRow = new WrapPanel();
        foreach (string density in ThemeManager.Densities)
        {
            string captured = density;
            var button = Ui.Btn(density, () => ApplyDensity(captured), "ghost chip");
            button.Margin = new Thickness(0, 0, 8, 6);
            densityRow.Children.Add(button);
            _densityButtons[density] = button;
        }

        body.Children.Add(densityRow);

        var fontHeader = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        fontHeader.Children.Add(Ui.Text("Text size", null, false, 13, FontWeight.SemiBold));
        _fontSizeLabel = Ui.Kicker("13 px");
        Grid.SetColumn(_fontSizeLabel, 1);
        fontHeader.Children.Add(_fontSizeLabel);
        body.Children.Add(fontHeader);

        _fontSizeSlider = new Slider
        {
            Minimum = 10,
            Maximum = 16,
            TickFrequency = 1,
            IsSnapToTickEnabled = true,
            Value = _services.Settings.Current.FontSize,
        };
        _fontSizeSlider.PropertyChanged += (_, args) =>
        {
            if (args.Property == Slider.ValueProperty)
            {
                OnFontSliderChanged();
            }
        };
        body.Children.Add(_fontSizeSlider);

        var fontPreviewBody = Ui.VStack(4);
        fontPreviewBody.Children.Add(Ui.Muted("LIVE PREVIEW", false, 10.5));
        fontPreviewBody.Children.Add(Ui.Text("Aa — clean text at your chosen size", null, true));
        body.Children.Add(Ui.Inset(fontPreviewBody, new Thickness(12, 10)));

        body.Children.Add(Ui.Rule(4, 4));

        _gradientToggle = SettingToggle(
            settings => settings.AccentGradient,
            (settings, value) =>
            {
                settings.AccentGradient = value;
                ApplyAndSaveTheme();
            });
        body.Children.Add(ToggleRow("Gradient accents", "Blend both accents across buttons and rails.",
            _gradientToggle));

        return card;
    }

    private Border BuildPresetCard(ThemePresetInfo preset)
    {
        var dots = Ui.HStack(6);
        foreach (string hex in new[] { preset.Background, preset.Panel, preset.Accent, preset.AccentAlt, preset.Text })
        {
            dots.Children.Add(new Border
            {
                Width = 15,
                Height = 15,
                CornerRadius = new CornerRadius(8),
                Background = new SolidColorBrush(Color.Parse(hex)),
                BorderBrush = Ui.Brush("LineStrongBrush"),
                BorderThickness = new Thickness(1),
            });
        }

        var body = Ui.VStack(6);
        body.Children.Add(dots);
        body.Children.Add(Ui.Text(preset.Name, null, false, 13, FontWeight.SemiBold));
        body.Children.Add(Ui.Muted(preset.Tagline, true, 10.5));

        var card = new Border { Width = 178, Child = body };
        card.Classes.Add("preset-card");
        card.PointerPressed += (_, args) =>
        {
            if (args.GetCurrentPoint(card).Properties.IsLeftButtonPressed)
            {
                ApplyPreset(preset);
            }
        };
        return card;
    }

    // ============================================================= behaviour

    private Control BuildBehaviourTab()
    {
        var root = Ui.VStack(16);

        var (confirmCard, confirmBody) = SectionCard("Confirmations");
        confirmBody.Children.Add(ToggleRow("Ask before removing a package", "Removing drops it from the library.",
            SettingToggle(s => s.ConfirmDelete, (s, v) => { s.ConfirmDelete = v; _services.Settings.Save(); })));
        confirmBody.Children.Add(ToggleRow("Ask before unloading", "Unloading restores replaced files.",
            SettingToggle(s => s.ConfirmUnload, (s, v) => { s.ConfirmUnload = v; _services.Settings.Save(); })));
        root.Children.Add(confirmCard);

        var (importCard, importBody) = SectionCard("Import defaults");
        importBody.Children.Add(ToggleRow("Verify SHA-256 on import", "Hash every archive on arrival.",
            SettingToggle(s => s.AutoVerifyImport, (s, v) => { s.AutoVerifyImport = v; _services.Settings.Save(); })));
        importBody.Children.Add(ToggleRow("Enable new packages", "Add imports to the queue straight away.",
            SettingToggle(s => s.EnableNewMods, (s, v) => { s.EnableNewMods = v; _services.Settings.Save(); })));
        root.Children.Add(importCard);

        var (startCard, startBody) = SectionCard("Startup");
        startBody.Children.Add(ToggleRow("Remember the last page", "Otherwise the start page below is used.",
            SettingToggle(s => s.RememberLastPage, (s, v) =>
            {
                s.RememberLastPage = v;
                _services.Settings.Save();
                RefreshSettings();
            })));

        _startPageCombo = Ui.Drop(StartPageChoices, _services.Settings.Current.StartPage, value =>
        {
            if (_suppressSettingEvents)
            {
                return;
            }

            _services.Settings.Current.StartPage = value;
            _services.Settings.Save();
        });
        _startPageCombo.HorizontalAlignment = HorizontalAlignment.Right;
        _startPageCombo.MinWidth = 180;
        startBody.Children.Add(ToggleRow("Start page", null, _startPageCombo, stretchValue: true));
        root.Children.Add(startCard);

        var (queueCard, queueBody) = SectionCard("Keyboard");
        queueBody.Children.Add(Ui.Muted(
            "Ctrl+K jump · Ctrl+F search · Ctrl+D or F5 deploy · Ctrl+1…8 pages", true, 11.5));
        root.Children.Add(queueCard);

        return root;
    }

    // ============================================================== downloads

    private Control BuildDownloadsTab()
    {
        var root = Ui.VStack(16);

        var (limitCard, limitBody) = SectionCard("Download ceiling");
        var limitHeader = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        limitHeader.Children.Add(Ui.Text("Largest accepted download", null, false, 13, FontWeight.SemiBold));
        _downloadLimitLabel = Ui.Kicker("Auto");
        Grid.SetColumn(_downloadLimitLabel, 1);
        limitHeader.Children.Add(_downloadLimitLabel);
        limitBody.Children.Add(limitHeader);

        limitBody.Children.Add(ToggleRow("Automatic ceiling",
            "A quarter of free space, capped at 64 GB. Recommended for large assets.",
            SettingToggle(s => s.AutoDownloadLimit, (s, value) =>
            {
                s.AutoDownloadLimit = value;
                _services.Settings.Save();
                if (_downloadLimit is not null)
                {
                    _downloadLimit.IsEnabled = !value;
                }

                UpdateDownloadLimitLabel();
            })));

        _downloadLimit = new Slider
        {
            Minimum = AppSettings.MinDownloadMb,
            Maximum = AppSettings.MaxDownloadMbLimit,
            TickFrequency = 1024,
            IsSnapToTickEnabled = true,
            IsEnabled = !_services.Settings.Current.AutoDownloadLimit,
            Value = Math.Clamp(
                _services.Settings.Current.MaxDownloadMb,
                AppSettings.MinDownloadMb,
                AppSettings.MaxDownloadMbLimit),
        };
        _downloadLimit.PropertyChanged += (_, args) =>
        {
            if (args.Property != Slider.ValueProperty || _suppressSettingEvents)
            {
                return;
            }

            int megabytes = (int)Math.Round(_downloadLimit.Value);
            _services.Settings.Current.MaxDownloadMb = megabytes;
            _services.Settings.Save();
            UpdateDownloadLimitLabel();
        };
        limitBody.Children.Add(_downloadLimit);
        root.Children.Add(limitCard);

        var (authorCard, authorBody) = SectionCard("Mod maker defaults");
        _defaultAuthorBox = Ui.Field("Author name used for new packages", _services.Settings.Current.DefaultAuthor);
        _defaultAuthorBox.TextChanged += (_, _) =>
        {
            if (_suppressSettingEvents)
            {
                return;
            }

            _services.Settings.Current.DefaultAuthor = _defaultAuthorBox.Text?.Trim() ?? "";
            _services.Settings.Save();
        };
        authorBody.Children.Add(_defaultAuthorBox);
        root.Children.Add(authorCard);

        var (afterCard, afterBody) = SectionCard("After a fetch");
        afterBody.Children.Add(ToggleRow("Open the imported package", "Jump to it in the library.",
            SettingToggle(s => s.OpenAfterFetch, (s, v) => { s.OpenAfterFetch = v; _services.Settings.Save(); })));
        root.Children.Add(afterCard);

        var (recentCard, recentBody) = SectionCard("Recent links");
        _recentLinksPanel = Ui.VStack(6);
        recentBody.Children.Add(_recentLinksPanel);
        var clear = Ui.Btn("Clear history", () =>
        {
            _services.Settings.Current.RecentLinks.Clear();
            _services.Settings.Save();
            RefreshRecentLinks();
        }, "ghost chip");
        clear.HorizontalAlignment = HorizontalAlignment.Right;
        recentBody.Children.Add(clear);
        root.Children.Add(recentCard);

        return root;
    }

    private void UpdateDownloadLimitLabel()
    {
        if (_downloadLimitLabel is null)
        {
            return;
        }

        if (_services.Settings.Current.AutoDownloadLimit)
        {
            _downloadLimitLabel.Text = "Auto · " + PackageFetcher.FormatBytes(
                PackageFetcher.AutoLimitBytes());
            return;
        }

        int megabytes = _services.Settings.Current.MaxDownloadMb;
        _downloadLimitLabel.Text = megabytes >= 1024
            ? $"{megabytes / 1024.0:0.#} GB"
            : $"{megabytes} MB";
    }

    private void RefreshRecentLinks()
    {
        if (_recentLinksPanel is null)
        {
            return;
        }

        Ui.Clear(_recentLinksPanel);
        var links = _services.Settings.Current.RecentLinks;
        if (links.Count == 0)
        {
            _recentLinksPanel.Children.Add(Ui.Muted("No links fetched yet on this machine.", true, 11.5));
            return;
        }

        foreach (string link in links.Take(8).ToList())
        {
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
            var text = Ui.Mono(link, true);
            text.VerticalAlignment = VerticalAlignment.Center;
            row.Children.Add(text);

            var copy = Ui.Btn("Copy", () =>
            {
                if (TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard)
                {
                    _ = clipboard.SetTextAsync(link);
                }
            }, "ghost chip");
            Grid.SetColumn(copy, 1);
            row.Children.Add(copy);

            _recentLinksPanel.Children.Add(Ui.Inset(row, new Thickness(12, 8)));
        }
    }

    // ================================================================ storage

    private Control BuildStorageTab()
    {
        var root = Ui.VStack(16);

        var (storageCard, storageBody) = SectionCard("Storage");
        var storageRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        _dataRootText = Ui.Mono(_services.Root, true);
        storageRow.Children.Add(Ui.Inset(_dataRootText, new Thickness(14, 11)));

        var openData = Ui.Btn("Open folder", () => OpenFolderInExplorer(_services.Root), "soft chip",
            "Open the data root in File Explorer");
        openData.Margin = new Thickness(10, 0, 0, 0);
        openData.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(openData, 1);
        storageRow.Children.Add(openData);
        storageBody.Children.Add(storageRow);
        storageBody.Children.Add(Ui.Muted("VIMM_DATA_ROOT overrides this location at launch.", true, 11));

        var settingsRow = new WrapPanel();
        settingsRow.Children.Add(Spaced(Ui.Btn("Open settings file", () =>
            OpenFolderInExplorer(Path.GetDirectoryName(_services.Settings.FilePath) ?? _services.Root),
            "ghost chip", "Show data/settings.json in File Explorer")));
        storageBody.Children.Add(settingsRow);
        root.Children.Add(storageCard);

        var (logCard, logBody) = SectionCard("Logs");
        logBody.Children.Add(Ui.Kicker(AppInfo.DisplayVersion + " · " + AppInfo.Channel));
        logBody.Children.Add(Ui.Muted(AppInfo.SigningStatus, true, 11.5));
        logBody.Children.Add(Ui.Rule(6, 4));
        var logRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        _logPathText = Ui.Mono(AppLog.FilePath ?? "Logging is not configured.", true);
        logRow.Children.Add(Ui.Inset(_logPathText, new Thickness(14, 11)));
        var openLogs = Ui.Btn("Open logs", () =>
        {
            string? log = AppLog.FilePath;
            string folder = log is null ? _services.Root : Path.GetDirectoryName(log) ?? _services.Root;
            OpenFolderInExplorer(folder);
        }, "soft chip", "Open the local audit log folder");
        openLogs.Margin = new Thickness(10, 0, 0, 0);
        openLogs.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(openLogs, 1);
        logRow.Children.Add(openLogs);
        logBody.Children.Add(logRow);
        root.Children.Add(logCard);

        var (resetCard, resetBody) = SectionCard("Reset");
        resetBody.Children.Add(Ui.Muted(
            "Clears appearance and behaviour settings. Library, profiles and history are kept.", true, 11.5));
        var resetRow = new WrapPanel();
        resetRow.HorizontalAlignment = HorizontalAlignment.Right;
        resetRow.Children.Add(Spaced(Ui.BusyBtn("Reset appearance", ResetSettingsAsync, "ghost chip")));
        resetRow.Children.Add(Spaced(Ui.BusyBtn("Reset every setting", ResetAllSettingsAsync, "danger chip")));
        resetBody.Children.Add(resetRow);
        root.Children.Add(resetCard);

        return root;
    }

    // ================================================================== about

    private Control BuildAboutTab()
    {
        var root = Ui.VStack(16);

        var (aboutCard, aboutBody) = SectionCard("Build");
        aboutBody.Children.Add(Ui.Text($"{AppInfo.DisplayVersion} · {AppInfo.Channel}", null, false, 14, FontWeight.SemiBold));
        aboutBody.Children.Add(Ui.Muted(AppInfo.SigningStatus, true, 11.5));
        root.Children.Add(aboutCard);

        var (formatCard, formatBody) = SectionCard("Supported formats");
        formatBody.Children.Add(FormatRow("Packages", ".zip with vmm-manifest.json (current) or vi-mod.json (legacy); .7z and .rar unpack on import; folders; single files"));
        formatBody.Children.Add(FormatRow("Links", "Direct archive links, or a mod page read once to find its file"));
        formatBody.Children.Add(FormatRow("Payloads (opaque)", ".dds .png .tga .ytd .ydd .yft .meta .xml .json .ini .dll .lua .pak .bin .fbx .obj .glb"));
        formatBody.Children.Add(FormatRow("Not read directly", ".oiv installers and .rpf containers — deployed as data, never parsed"));
        root.Children.Add(formatCard);

        var (creditCard, creditBody) = SectionCard("Credits");
        creditBody.Children.Add(CreditRow("Avalonia UI", "MIT", "UI framework"));
        creditBody.Children.Add(CreditRow(".NET", "MIT", "Runtime"));
        creditBody.Children.Add(CreditRow("SharpCompress", "MIT", "7z and RAR extraction"));
        creditBody.Children.Add(CreditRow("PercyStar", "External", "Rust RPF9 explorer by rpatty-dev"));
        root.Children.Add(creditCard);

        return root;
    }

    private static Border FormatRow(string label, string detail)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("150,*") };
        var name = Ui.Text(label, null, false, 12.5, FontWeight.SemiBold);
        name.Margin = new Thickness(0, 0, 10, 0);
        grid.Children.Add(name);
        var value = Ui.Text(detail, "muted", true, 11.5);
        Grid.SetColumn(value, 1);
        grid.Children.Add(value);
        return Ui.Inset(grid, new Thickness(14, 10));
    }

    private static Border CreditRow(string name, string licence, string detail)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("150,Auto,*") };
        grid.Children.Add(Ui.Text(name, null, false, 12.5, FontWeight.SemiBold));
        var badge = Ui.Badge(licence);
        Grid.SetColumn(badge, 1);
        badge.Margin = new Thickness(0, 0, 12, 0);
        grid.Children.Add(badge);
        var value = Ui.Muted(detail, true, 11);
        Grid.SetColumn(value, 2);
        grid.Children.Add(value);
        return Ui.Inset(grid, new Thickness(14, 10));
    }

    // ================================================================ helpers

    private ToggleSwitch SettingToggle(Func<AppSettings, bool> get, Action<AppSettings, bool> set)
    {
        var toggle = new ToggleSwitch
        {
            IsChecked = get(_services.Settings.Current),
            OnContent = "On",
            OffContent = "Off",
            VerticalAlignment = VerticalAlignment.Center,
        };
        toggle.IsCheckedChanged += (_, _) =>
        {
            if (_suppressSettingEvents)
            {
                return;
            }

            set(_services.Settings.Current, toggle.IsChecked == true);
        };
        _settingToggles.Add((toggle, get, set));
        return toggle;
    }

    private static Border ToggleRow(string title, string? help, Control control, bool stretchValue = false)
    {
        var text = Ui.VStack(3);
        text.Children.Add(Ui.Text(title, null, true, 13, FontWeight.SemiBold));
        if (!string.IsNullOrWhiteSpace(help))
        {
            text.Children.Add(Ui.Muted(help, true, 11.5));
        }

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        grid.Children.Add(text);
        control.VerticalAlignment = VerticalAlignment.Center;
        control.Margin = new Thickness(16, 0, 0, 0);
        if (!stretchValue)
        {
            control.HorizontalAlignment = HorizontalAlignment.Right;
        }

        Grid.SetColumn(control, 1);
        grid.Children.Add(control);
        return Ui.Inset(grid, new Thickness(16, 12));
    }

    // =============================================================== refresh

    private void RefreshSettings()
    {
        if (_settingsTabBody is null)
        {
            return;
        }

        var settings = _services.Settings.Current;
        _suppressSettingEvents = true;
        try
        {
            foreach (var (toggle, get, _) in _settingToggles)
            {
                toggle.IsChecked = get(settings);
            }

            if (_startPageCombo is not null)
            {
                _startPageCombo.SelectedItem = StartPageChoices.FirstOrDefault(choice =>
                    string.Equals(choice, settings.StartPage, StringComparison.OrdinalIgnoreCase)) ?? "Overview";
            }

            if (_downloadLimit is not null)
            {
                _downloadLimit.Value = Math.Clamp(
                    settings.MaxDownloadMb, AppSettings.MinDownloadMb, AppSettings.MaxDownloadMbLimit);
                _downloadLimit.IsEnabled = !settings.AutoDownloadLimit;
            }

            if (_defaultAuthorBox is not null && !_defaultAuthorBox.IsFocused)
            {
                _defaultAuthorBox.Text = settings.DefaultAuthor;
            }
        }
        finally
        {
            _suppressSettingEvents = false;
        }

        UpdateDownloadLimitLabel();
        RefreshRecentLinks();

        if (_presetCards.Count > 0)
        {
            RefreshColorTokens(settings);
        }

        foreach (var (name, card) in _presetCards)
        {
            bool active = string.Equals(settings.ThemePreset, name, StringComparison.OrdinalIgnoreCase);
            if (active && !card.Classes.Contains("selected"))
            {
                card.Classes.Add("selected");
            }
            else if (!active && card.Classes.Contains("selected"))
            {
                card.Classes.Remove("selected");
            }
        }

        foreach (var (style, button) in _cornerButtons)
        {
            bool active = string.Equals(settings.CornerStyle, style, StringComparison.OrdinalIgnoreCase);
            button.Classes.Clear();
            Ui.AddClasses(button, active ? "primary chip" : "ghost chip");
        }

        foreach (var (density, button) in _densityButtons)
        {
            bool active = string.Equals(settings.Density, density, StringComparison.OrdinalIgnoreCase);
            button.Classes.Clear();
            Ui.AddClasses(button, active ? "primary chip" : "ghost chip");
        }

        if (_fontSizeSlider is not null)
        {
            _suppressFontEvent = true;
            _fontSizeSlider.Value = Math.Clamp(settings.FontSize, 10, 16);
            _suppressFontEvent = false;
        }

        if (_fontSizeLabel is not null)
        {
            _fontSizeLabel.Text = $"{settings.FontSize} px";
        }

        if (_dataRootText is not null)
        {
            _dataRootText.Text = _services.Root;
        }

        if (_logPathText is not null)
        {
            _logPathText.Text = AppLog.FilePath ?? "Logging is not configured.";
        }

        if (_colorRows.Count > 0)
        {
            RefreshColorEditor(settings);
        }
    }

    private void RefreshColorTokens(AppSettings settings)
    {
        foreach (var (key, _, _) in ColorOptions)
        {
            if (_colorRows.TryGetValue(key, out var row))
            {
                string value = GetColor(settings, key);
                Ui.SetSwatch(row.Swatch, value);
                bool selected = string.Equals(_selectedColorKey, key, StringComparison.Ordinal);
                row.Button.Classes.Clear();
                Ui.AddClasses(row.Button, selected ? "color-token selected" : "color-token");
            }
        }
    }

    private void RefreshPresetCards(AppSettings settings)
    {
        foreach (var (name, card) in _presetCards)
        {
            bool active = string.Equals(settings.ThemePreset, name, StringComparison.OrdinalIgnoreCase);
            if (active && !card.Classes.Contains("selected"))
            {
                card.Classes.Add("selected");
            }
            else if (!active && card.Classes.Contains("selected"))
            {
                card.Classes.Remove("selected");
            }
        }
    }

    private void SelectColorToken(string key)
    {
        _selectedColorKey = key;
        var settings = _services.Settings.Current;
        RefreshColorTokens(settings);
        RefreshColorEditor(settings);
    }

    private void RefreshColorEditor(AppSettings settings)
    {
        if (_colorWheel is null || _colorPreview is null || _colorTokenName is null
            || _colorTokenHelp is null || _colorBrightness is null)
        {
            return;
        }

        string value = GetColor(settings, _selectedColorKey);
        Color color = Color.TryParse(value, out Color parsed) ? parsed : Color.Parse("#8b5cf6");
        var option = Array.Find(ColorOptions, item => item.Key == _selectedColorKey);
        _colorTokenName.Text = option.Label;
        _colorTokenHelp.Text = option.Help;
        Ui.SetSwatch(_colorPreview, value);
        _colorWheel.SetColor(color);

        _suppressColorEvent = true;
        _colorBrightness.Value = Math.Clamp(_colorWheel.Brightness, 0, 1);
        _suppressColorEvent = false;
    }

    private void OnColorWheelChanged(Color color) => ApplySelectedColor(color);

    private void ApplySelectedColor(Color color)
    {
        var settings = _services.Settings.Current;
        SetColor(settings, _selectedColorKey, ToHex(color));
        settings.ThemePreset = "Custom";
        _services.Settings.Save();
        ThemeManager.Apply(settings);
        RefreshColorTokens(settings);
        RefreshPresetCards(settings);
        Ui.SetSwatch(_colorPreview, GetColor(settings, _selectedColorKey));
        if (_pages.ContainsKey(0))
        {
            RefreshOverview();
        }
    }

    private void ApplyAndSaveTheme()
    {
        _services.Settings.Save();
        ThemeManager.Apply(_services.Settings.Current);
        RefreshSettings();
        if (_pages.ContainsKey(0))
        {
            RefreshOverview();
        }
    }

    private void ApplyCornerStyle(string style)
    {
        var settings = _services.Settings.Current;
        settings.CornerStyle = style;
        _services.Settings.Save();
        ThemeManager.Apply(settings);
        RefreshSettings();
    }

    private void ApplyDensity(string density)
    {
        var settings = _services.Settings.Current;
        settings.Density = density;
        _services.Settings.Save();
        ApplyDensity();
        RefreshSettings();
        Dispatcher.UIThread.Post(ApplyFontScale, Avalonia.Threading.DispatcherPriority.Render);
    }

    private void ApplyPreset(ThemePresetInfo preset)
    {
        var settings = _services.Settings.Current;
        ThemeManager.ApplyPreset(settings, preset);
        _services.Settings.Save();
        ThemeManager.Apply(settings);
        _selectedColorKey = "accent";
        RefreshSettings();
        if (_pages.ContainsKey(0))
        {
            RefreshOverview();
        }
    }

    private async Task ResetSettingsAsync()
    {
        bool confirmed = await Dialogs.Confirm(this, "Reset appearance",
            "Restore the Pink palette, rounded corners, comfortable spacing and the default text size?", "Reset");
        if (!confirmed)
        {
            return;
        }

        _services.Settings.Current.ResetColors();
        _services.Settings.Current.FontSize = 13;
        _services.Settings.Save();
        ThemeManager.Apply(_services.Settings.Current);
        ApplyDensity();
        _selectedColorKey = "accent";
        RefreshSettings();
        ApplyFontScale();
        if (_pages.ContainsKey(0))
        {
            RefreshOverview();
        }
    }

    private async Task ResetAllSettingsAsync()
    {
        bool confirmed = await Dialogs.Confirm(this, "Reset every setting",
            "Reset appearance, confirmations, import rules, download limits, startup behaviour and recent links?\n\n"
            + "Your library, profiles and history are not touched.", "Reset everything", true);
        if (!confirmed)
        {
            return;
        }

        var settings = _services.Settings.Current;
        string target = settings.TargetPath;
        settings.ResetAll();
        settings.TargetPath = target;
        _services.Settings.Save();
        ThemeManager.Apply(settings);
        ApplyDensity();
        _selectedColorKey = "accent";
        RefreshSettings();
        ApplyFontScale();
        RefreshAll();
    }

    private void OnFontSliderChanged()
    {
        if (_suppressFontEvent || _fontSizeSlider is null)
        {
            return;
        }

        int size = (int)Math.Round(_fontSizeSlider.Value);
        var settings = _services.Settings.Current;
        settings.FontSize = size;
        _fontSizeLabel.Text = $"{size} px";
        _services.Settings.Save();
        ThemeManager.Apply(settings);
        ApplyFontScale();
    }

    private static string GetColor(AppSettings settings, string key) => key switch
    {
        "accent" => settings.Accent,
        "accent2" => settings.Accent2,
        "background" => settings.Background,
        "surface" => settings.Surface,
        "panel" => settings.Panel,
        "text" => settings.Text,
        "muted" => settings.Muted,
        _ => "#8b5cf6",
    };

    private static void SetColor(AppSettings settings, string key, string value)
    {
        switch (key)
        {
            case "accent": settings.Accent = value; break;
            case "accent2": settings.Accent2 = value; break;
            case "background": settings.Background = value; break;
            case "surface": settings.Surface = value; break;
            case "panel": settings.Panel = value; break;
            case "text": settings.Text = value; break;
            case "muted": settings.Muted = value; break;
        }
    }

    private static string ToHex(Color color) =>
        $"#{color.R:X2}{color.G:X2}{color.B:X2}".ToLowerInvariant();
}
