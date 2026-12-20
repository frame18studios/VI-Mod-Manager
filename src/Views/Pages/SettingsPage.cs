using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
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
        ("Downloads & updates", window => window.BuildDownloadsTab()),
        ("Storage", window => window.BuildStorageTab()),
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
    private TextBlock _dedupeInfo = null!;
    private StackPanel _storageLedgerPanel = null!;
    private TextBlock _adapterInfo = null!;
    private TextBlock _updateStatus = null!;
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
            AutomationProperties.SetName(button, SettingsTabs[index].Label);
            AutomationProperties.SetControlTypeOverride(button, AutomationControlType.TabItem);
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
            AutomationProperties.SetItemStatus(button, active ? "Selected" : null);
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
        if (_settingsTabIndex == 3)
        {
            RefreshStorageSummaries();
        }
    }

    /// <summary>Recomputes the Storage tab whenever it is shown or after a mutation.</summary>
    private void RefreshStorageSummaries()
    {
        if (_storageLedgerPanel is not null)
        {
            Ui.RunGuarded(this, "Storage ledger", RefreshStorageLedgerAsync);
        }

        if (_dedupeInfo is not null)
        {
            Ui.RunGuarded(this, "Duplicate analysis", RefreshDuplicateSummaryAsync);
        }

        if (_adapterInfo is not null)
        {
            RefreshAdapterSummary();
        }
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
        AutomationProperties.SetName(_colorWheel, "Accent colour wheel");
        AutomationProperties.SetHelpText(_colorWheel,
            "Click or drag to choose hue and saturation. Use the brightness slider for lightness.");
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
        AutomationProperties.SetName(_colorBrightness, "Colour brightness");
        AutomationProperties.SetHelpText(_colorBrightness,
            "Adjusts how light or dark the selected colour token is.");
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
        _fontSizeLabel = Ui.Kicker(
            $"{ThemeManager.EffectiveBodySize(_services.Settings.Current.FontSize):0.#} px body");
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
        AutomationProperties.SetName(_fontSizeSlider, "Text size");
        AutomationProperties.SetHelpText(_fontSizeSlider,
            "Scales every text style. The label shows the resulting body size; lists rebuilt later scale too.");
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
        body.Children.Add(ToggleRow("Gradient accents",
            "Blend both accents across buttons, rails and the window background.",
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
        card.Focusable = true;
        AutomationProperties.SetName(card, $"{preset.Name} theme. {preset.Tagline}");
        AutomationProperties.SetHelpText(card, "Enter applies this theme.");
        card.PointerPressed += (_, args) =>
        {
            if (args.GetCurrentPoint(card).Properties.IsLeftButtonPressed)
            {
                ApplyPreset(preset);
            }
        };
        card.KeyDown += (_, args) =>
        {
            if (args.Key is Key.Enter or Key.Space)
            {
                args.Handled = true;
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

        var (deployCard, deployBody) = SectionCard("Deployment");
        deployBody.Children.Add(ToggleRow(
            "Hard-link deployed files",
            "Link same-volume payloads instead of copying them. Any link failure falls back to a copy; the target and data folder must share a volume for links to apply.",
            SettingToggle(s => s.UseTargetHardLinks, (s, value) =>
            {
                s.UseTargetHardLinks = value;
                _services.Manager.UseTargetHardLinks = value;
                _services.Settings.Save();
            })));
        root.Children.Add(deployCard);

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
        }, "Start page");
        _startPageCombo.HorizontalAlignment = HorizontalAlignment.Right;
        _startPageCombo.MinWidth = 180;
        startBody.Children.Add(ToggleRow("Start page", null, _startPageCombo, stretchValue: true));
        root.Children.Add(startCard);

        var (queueCard, queueBody) = SectionCard("Keyboard");
        queueBody.Children.Add(Ui.Muted(
            "Ctrl+K command palette · Ctrl+F search · Ctrl+D deploy enabled · F5 refresh · Ctrl+1…8 pages · Ctrl+Z undo · F1 shortcuts",
            true, 11.5));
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
        AutomationProperties.SetName(_downloadLimit, "Largest accepted download in MB");
        AutomationProperties.SetHelpText(_downloadLimit,
            "Downloads larger than this are refused before any bytes are written.");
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

        var (linkCard, linkBody) = SectionCard("Browser links and updates");
        linkBody.Children.Add(ToggleRow("Register vmm:// links",
            "Opt-in per-user Windows handler for vmm://install?url=… links. No changes to system-wide file associations.",
            SettingToggle(s => s.RegisterUriProtocol, (s, v) =>
            {
                s.RegisterUriProtocol = v;
                try
                {
                    if (v)
                    {
                        UriProtocol.Register();
                    }
                    else
                    {
                        UriProtocol.Unregister();
                    }
                }
                catch (Exception exception)
                {
                    s.RegisterUriProtocol = !v;
                    RefreshSettings();
                    _ = Dialogs.Info(this, "Browser link registration", exception.Message);
                }

                _services.Settings.Save();
            })));
        linkBody.Children.Add(ToggleRow("Allow source link checks",
            "Opt in before the app can re-query URLs saved with imported packages.",
            SettingToggle(s => s.EnableUpdateChecks, (s, v) =>
            {
                s.EnableUpdateChecks = v;
                _services.Settings.Save();
            })));
        linkBody.Children.Add(Ui.Muted(
            "Checks read public HTTPS response headers only. No downloads, logins, CAPTCHA solving or paywall bypassing; "
            + "a changed header flags a possible update, never a confirmed version. Run checks from the Updates button in the Library.",
            true, 11));
        root.Children.Add(linkCard);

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

        StorageUsage usage = _services.Manager.MeasureStorage();
        storageBody.Children.Add(Ui.Muted(
            $"{usage.Packages} package(s) · library {PackageFetcher.FormatBytes(usage.ModsBytes)} "
            + $"· backups {PackageFetcher.FormatBytes(usage.BackupsBytes)} ({usage.BackupBlobs} blob(s)) "
            + $"· payload cache {PackageFetcher.FormatBytes(usage.PayloadBytes)}",
            true, 11.5));

        // Disk-space guard context: the deploy plan already blocks when free space is short.
        string targetPath = _services.Settings.Current.TargetPath.Trim();
        var space = new List<string>();
        if (targetPath.Length > 0 && Directory.Exists(targetPath))
        {
            try
            {
                space.Add($"target {PackageFetcher.FormatBytes(_services.Manager.FreeSpaceProbe(targetPath))} free");
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
            {
                // A volume that cannot be queried is simply not shown.
            }
        }

        if (Directory.Exists(_services.BackupsDir))
        {
            try
            {
                space.Add($"backups {PackageFetcher.FormatBytes(_services.Manager.FreeSpaceProbe(_services.BackupsDir))} free");
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
            {
                // Ignore an unqueryable volume.
            }
        }

        if (space.Count > 0)
        {
            storageBody.Children.Add(Ui.Muted(string.Join(" · ", space) + " (deploy blocks when short)", true, 11));
        }

        var settingsRow = new WrapPanel();
        settingsRow.Children.Add(Spaced(Ui.Btn("Open settings file", () =>
            RevealInExplorer(_services.Settings.FilePath),
            "ghost chip", "Reveal data/settings.json in File Explorer")));
        settingsRow.Children.Add(Spaced(Ui.Btn("Recycle bin →",
            () => GoTab(Pages.Activity, Tabs.ActivityTrash), "ghost chip",
            "Retention limits and emptying live on the Activity page")));
        storageBody.Children.Add(settingsRow);
        root.Children.Add(storageCard);

        var (ledgerCard, ledgerBody) = SectionCard("Package storage");
        ledgerBody.Children.Add(Ui.Muted(
            "Where each package's bytes are: the archive, the deployed files and its backups. Read-only estimate; backups are shared per original file.",
            true, 11));
        _storageLedgerPanel = Ui.VStack(4);
        ledgerBody.Children.Add(_storageLedgerPanel);
        ledgerBody.Children.Add(Spaced(Ui.BusyBtn("Refresh ledger", RefreshStorageLedgerAsync, "ghost chip")));
        root.Children.Add(ledgerCard);

        var (dedupeCard, dedupeBody) = SectionCard("Library deduplication");
        dedupeBody.Children.Add(ToggleRow("Allow hard-link dedupe",
            "An explicit pass can make byte-identical archives share one physical file in the private library.",
            SettingToggle(s => s.UsePackageHardLinks, (s, value) =>
            {
                s.UsePackageHardLinks = value;
                _services.Settings.Save();
                Ui.RunGuarded(this, "Duplicate analysis", RefreshDuplicateSummaryAsync);
            })));
        _dedupeInfo = Ui.Muted("Analyzing…", true, 11.5);
        dedupeBody.Children.Add(_dedupeInfo);
        var dedupeRow = new WrapPanel();
        dedupeRow.Children.Add(Spaced(Ui.BusyBtn("Analyze duplicates", RefreshDuplicateSummaryAsync, "ghost chip")));
        dedupeRow.Children.Add(Spaced(Ui.BusyBtn("Reclaim space", ReclaimPackageSpaceAsync, "primary chip")));
        dedupeBody.Children.Add(dedupeRow);
        dedupeBody.Children.Add(Ui.Muted(
            "Only verified copies are linked; a changed archive is skipped. Editing one linked archive also edits its twins, so treat imported packages as immutable.",
            true, 10.5));
        root.Children.Add(dedupeCard);

        var (adapterCard, adapterBody) = SectionCard("Opaque adapters");
        _adapterInfo = Ui.Muted("Loading…", true, 11.5);
        adapterBody.Children.Add(_adapterInfo);
        adapterBody.Children.Add(Ui.Muted(
            "Drop data-only `*.vmmadapter.json` files here to label extra whole-file types. Descriptors cannot "
            + "run commands or launch tools; RPF/RPF9 rules are built in and stay opaque.",
            true, 11));
        adapterBody.Children.Add(Ui.Btn("Open adapters folder",
            () => OpenFolderInExplorer(_viewModel.OpaqueAdaptersDirectory), "ghost chip"));
        root.Children.Add(adapterCard);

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

    private async Task InstallUpdateFromFileAsync()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Choose a VI Mod Manager build",
            AllowMultiple = false,
            FileTypeFilter = new[]
            {
                new FilePickerFileType("VI Mod Manager executable")
                {
                    Patterns = new[] { "ViModManager*.exe" },
                },
                new FilePickerFileType("Executables") { Patterns = new[] { "*.exe" } },
            },
        });
        string? path = files.Count == 0 ? null : files[0].TryGetLocalPath();
        if (path is null)
        {
            return;
        }

        AppUpdateCandidate candidate;
        try
        {
            candidate = await Task.Run(() => AppUpdate.Inspect(path));
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or InvalidOperationException
                or FileNotFoundException)
        {
            _updateStatus.Text = "Could not read that build: " + exception.Message;
            return;
        }

        if (!candidate.LooksLikeOurApp)
        {
            _updateStatus.Text = "That file does not look like a VI Mod Manager build: " + candidate.Detail;
            await Dialogs.Info(this, "Not a VI Mod Manager build",
                "That executable does not identify itself as VI Mod Manager, so it was not installed.\n\n"
                + candidate.Detail);
            return;
        }

        string? current = Environment.ProcessPath;
        if (current is null)
        {
            _updateStatus.Text = "The running executable path is unknown.";
            return;
        }

        AppUpdateSwapPlan plan = AppUpdate.Plan(current, candidate.Path);
        if (!plan.CanApply)
        {
            _updateStatus.Text = plan.Detail;
            await Dialogs.Info(this, "Cannot install this update", plan.Detail);
            return;
        }

        bool confirmed = await Dialogs.Confirm(this, "Install update",
            $"Replace this running build with {candidate.Version} "
            + $"({PackageFetcher.FormatBytes(candidate.Bytes)})?\n\n"
            + $"SHA-256\n{candidate.Sha256}\n\n"
            + $"The current EXE is kept as\n{plan.BackupExe}\nuntil the new build starts. "
            + "Settings, mods, profiles and backups live outside the EXE and are not touched. "
            + "The app restarts now.",
            "Install and restart", danger: true);
        if (!confirmed)
        {
            return;
        }

        try
        {
            await Task.Run(() => AppUpdate.Swap(plan));
            AppUpdate.StartAfterExit(Environment.ProcessId, plan.CurrentExe);
            _updateStatus.Text = "Updated. Restarting…";
            if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            {
                desktop.Shutdown();
            }
            else
            {
                Close();
            }
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            _updateStatus.Text = "Update failed: " + exception.Message;
            await Dialogs.Info(this, "Update failed",
                exception.Message + "\n\nNothing was lost: the previous build is still at\n" + plan.BackupExe);
        }
    }

    private async Task CreateDiagnosticsBundleAsync()
    {
        try
        {
            ViModManager.Core.DiagnosticBundleResult result = await Task.Run(() => _viewModel.CreateDiagnosticBundle());
            await Dialogs.Info(this, "Diagnostics bundle created",
                $"Local-only ZIP created (no upload).\n\n{result.Path}\n\n{result.Included.Count} file(s) · {PackageFetcher.FormatBytes(result.Bytes)}");
        }
        catch (Exception exception)
        {
            await Dialogs.Info(this, "Diagnostics failed", exception.Message);
        }
    }

    private async Task EmptyTrashAsync()
    {
        if (_viewModel.Trash().Count == 0)
        {
            await Dialogs.Info(this, "Recycle bin", "The recycle bin is already empty.");
            return;
        }

        bool confirmed = await Dialogs.Confirm(
            this,
            "Empty recycle bin",
            "Permanently delete everything in the recycle bin? This cannot be undone.",
            confirmText: "Empty", danger: true);
        if (!confirmed)
        {
            return;
        }

        await Task.Run(() => _viewModel.EmptyTrash());
        RefreshAll();
    }

    private void RefreshAdapterSummary()
    {
        if (_adapterInfo is null)
        {
            return;
        }

        var catalog = _viewModel.LoadOpaqueAdapters();
        _adapterInfo.Text = $"{catalog.Adapters.Count} adapter rule(s) loaded"
            + (catalog.Errors.Count == 0 ? "." : $" · {catalog.Errors.Count} descriptor(s) skipped.");
        foreach (OpaqueAdapter adapter in catalog.Adapters.Take(6))
        {
            _adapterInfo.Text += $"\n  {adapter.DisplayName}: {string.Join(", ", adapter.Extensions)}";
        }
    }

    private bool _storageRefreshing;

    private async Task RefreshStorageLedgerAsync()
    {
        if (_storageLedgerPanel is null || _storageRefreshing)
        {
            return;
        }

        _storageRefreshing = true;
        try
        {
            Ui.Clear(_storageLedgerPanel);
            _storageLedgerPanel.Children.Add(Ui.Muted("Measuring package storage…", true, 11));
            IReadOnlyList<ModStorageUsage> usage;
            try
            {
                usage = await Task.Run(() => _services.Manager.MeasureModStorage());
            }
            catch (Exception exception)
            {
                _storageLedgerPanel.Children.Add(Ui.Muted(
                    "Could not measure storage: " + exception.Message, true, 11));
                return;
            }

            if (_storageLedgerPanel is null)
            {
                return;
            }

            Ui.Clear(_storageLedgerPanel);
            if (usage.Count == 0)
            {
                _storageLedgerPanel.Children.Add(Ui.Muted("No mods in the library.", true, 11));
                return;
            }

            var header = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto,Auto,Auto") };
            header.Children.Add(Ui.Muted("Mod", true, 10.5));
            AddLedgerCell(header, "Archive", 1);
            AddLedgerCell(header, "Deployed", 2);
            AddLedgerCell(header, "Backups", 3);
            AddLedgerCell(header, "Total", 4);
            _storageLedgerPanel.Children.Add(header);

            foreach (ModStorageUsage item in usage.Take(12))
            {
                var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto,Auto,Auto") };
                row.Children.Add(Ui.Text(item.Name, null, false, 11.5));
                AddLedgerCell(row, PackageFetcher.FormatBytes(item.ArchiveBytes), 1);
                AddLedgerCell(row, PackageFetcher.FormatBytes(item.DeployedBytes), 2);
                AddLedgerCell(row, PackageFetcher.FormatBytes(item.BackupBytes), 3);
                AddLedgerCell(row, PackageFetcher.FormatBytes(item.TotalBytes), 4);
                _storageLedgerPanel.Children.Add(row);
            }

            _storageLedgerPanel.Children.Add(Ui.Muted(
                $"{usage.Count} mod(s) · {PackageFetcher.FormatBytes(usage.Sum(item => item.TotalBytes))} tracked.",
                true, 10.5));
        }
        finally
        {
            _storageRefreshing = false;
        }
    }

    private static void AddLedgerCell(Grid row, string text, int column)
    {
        var cell = Ui.Mono(text, true);
        cell.HorizontalAlignment = HorizontalAlignment.Right;
        cell.Margin = new Thickness(14, 0, 0, 0);
        Grid.SetColumn(cell, column);
        row.Children.Add(cell);
    }

    private bool _dedupeAnalyzing;

    private async Task RefreshDuplicateSummaryAsync()
    {
        if (_dedupeInfo is null || _dedupeAnalyzing)
        {
            return;
        }

        if (!_services.Settings.Current.UsePackageHardLinks)
        {
            _dedupeInfo.Text = "Turn on hard-link dedupe to analyze and reclaim library space.";
            return;
        }

        if (!LibraryCompactor.PlatformSupported)
        {
            _dedupeInfo.Text = "Hard-link dedupe is available on Windows only.";
            return;
        }

        _dedupeAnalyzing = true;
        _dedupeInfo.Text = "Analyzing duplicates…";
        try
        {
            IReadOnlyList<PackageDuplicateGroup> groups;
            try
            {
                groups = await Task.Run(() => _viewModel.AnalyzePackageDuplicates());
            }
            catch (Exception exception)
            {
                if (_dedupeInfo is not null)
                {
                    _dedupeInfo.Text = "Could not analyze duplicates: " + exception.Message;
                }

                return;
            }

            if (_dedupeInfo is null)
            {
                return;
            }

            if (groups.Count == 0)
            {
                _dedupeInfo.Text = "No byte-identical package archives found.";
                return;
            }

            long reclaimable = groups.Sum(group => group.ReclaimableBytes);
            _dedupeInfo.Text =
                $"{groups.Count} duplicate group(s) · about {PackageFetcher.FormatBytes(reclaimable)} reclaimable\n"
                + string.Join("\n", groups.Take(5).Select(group =>
                    $"  {string.Join(", ", group.PackageNames.Take(3))} · {PackageFetcher.FormatBytes(group.BytesEach)} each"));
        }
        finally
        {
            _dedupeAnalyzing = false;
        }
    }

    private async Task ReclaimPackageSpaceAsync()
    {
        if (!_services.Settings.Current.UsePackageHardLinks)
        {
            await Dialogs.Info(this, "Library deduplication",
                "Turn on hard-link dedupe in Settings first.");
            return;
        }

        PackageCompactResult result = await Task.Run(() => _viewModel.CompactPackageDuplicates());
        RefreshStorageSummaries();
        string body = $"Linked {result.Linked} package(s) and reclaimed about {PackageFetcher.FormatBytes(result.ReclaimedBytes)}.";
        if (result.Errors.Count > 0)
        {
            body += "\n\nSkipped:\n" + string.Join("\n", result.Errors.Take(8).Select(error => "  " + error));
        }

        await Dialogs.Info(this, "Library deduplication", body);
    }

    // ================================================================== about

    private Control BuildAboutTab()
    {
        var root = Ui.VStack(16);

        var (aboutCard, aboutBody) = SectionCard("Build");
        aboutBody.Children.Add(Ui.Text($"{AppInfo.DisplayVersion} · {AppInfo.Channel}", null, false, 14, FontWeight.SemiBold));
        aboutBody.Children.Add(Ui.Muted(AppInfo.SigningStatus, true, 11.5));
        root.Children.Add(aboutCard);

        var (updateCard, updateBody) = SectionCard("Updates", "Manual, verified updates only");
        updateBody.Children.Add(Ui.Muted(
            "There is no auto-updater and no background network. Download a new build from the releases page, "
            + "then install it here: the EXE is replaced and the app restarts. Settings, mods, profiles and "
            + "backups live outside the EXE and are kept.",
            true, 11.5));
        var updateRow = new WrapPanel();
        updateRow.Children.Add(Spaced(Ui.Btn("Open releases page", () => OpenUrlInBrowser(
            "https://github.com/frame18studios/VI-Mod-Manager/releases"), "soft chip")));
        updateRow.Children.Add(Spaced(Ui.BusyBtn("Install update from file…", InstallUpdateFromFileAsync,
            "ghost chip", "Replace this build with a downloaded VI Mod Manager EXE and restart")));
        updateBody.Children.Add(updateRow);
        _updateStatus = Ui.Muted("", true, 11);
        updateBody.Children.Add(_updateStatus);
        root.Children.Add(updateCard);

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
        root.Children.Add(creditCard);

        var (dataCard, dataBody) = SectionCard("Data", "Everything is stored locally");
        dataBody.Children.Add(Ui.PropertyGrid(new (string Label, Control Value)[]
        {
            ("Data root", Ui.Mono(_services.Root, true)),
            ("Schema", Ui.Mono($"v{DataSchema.CurrentVersion}", true)),
            ("Settings", Ui.Mono(_services.Settings.FilePath, true)),
            ("Log", Ui.Mono(AppLog.FilePath ?? "Not configured", true)),
        }));
        root.Children.Add(dataCard);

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
        AutomationProperties.SetName(control, title);
        AutomationProperties.SetHelpText(control, string.IsNullOrWhiteSpace(help) ? title : help);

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
                    string.Equals(choice, settings.StartPage, StringComparison.OrdinalIgnoreCase)) ?? "Home";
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
            _fontSizeLabel.Text = $"{ThemeManager.EffectiveBodySize(settings.FontSize):0.#} px body";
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
        if (_pages.ContainsKey(Pages.Home))
        {
            RefreshOverview();
        }
    }

    private void ApplyAndSaveTheme()
    {
        _services.Settings.Save();
        ThemeManager.Apply(_services.Settings.Current);
        RefreshSettings();
        if (_pages.ContainsKey(Pages.Home))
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
    }

    private void ApplyPreset(ThemePresetInfo preset)
    {
        var settings = _services.Settings.Current;
        ThemeManager.ApplyPreset(settings, preset);
        _services.Settings.Save();
        ThemeManager.Apply(settings);
        _selectedColorKey = "accent";
        RefreshSettings();
        if (_pages.ContainsKey(Pages.Home))
        {
            RefreshOverview();
        }
    }

    private async Task ResetSettingsAsync()
    {
        bool confirmed = await Dialogs.Confirm(this, "Reset appearance",
            "Restore the default palette, rounded corners, comfortable spacing and the default text size?", "Reset");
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
        if (_pages.ContainsKey(Pages.Home))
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
        _fontSizeLabel.Text = $"{ThemeManager.EffectiveBodySize(size):0.#} px body";
        _services.Settings.Save();
        ThemeManager.Apply(settings);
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
