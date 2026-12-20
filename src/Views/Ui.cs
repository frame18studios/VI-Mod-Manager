using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;

namespace ViModManager.Views;

/// <summary>Shared control factory for consistent layout, spacing, visual hierarchy and accessibility.</summary>
internal static class Ui
{
    public static IBrush Brush(string key) =>
        Application.Current?.Resources[key] is IBrush brush ? brush : Brushes.Transparent;

    // --------------------------------------------------------------- type scale
    /// <summary>Binds a text block to the live type-scale token for a base (13 px) size.</summary>
    public static void BindTextTokens(TextBlock block, double baseSize)
    {
        block.Bind(TextBlock.FontSizeProperty,
            new DynamicResourceExtension(ThemeManager.FontSizeKey(baseSize)));
        block.Bind(TextBlock.LineHeightProperty,
            new DynamicResourceExtension(ThemeManager.LineHeightKey(baseSize)));
    }

    /// <summary>Binds any templated control's font size to the live type-scale token.</summary>
    public static void BindFontToken(TemplatedControl control, double baseSize) =>
        control.Bind(TemplatedControl.FontSizeProperty,
            new DynamicResourceExtension(ThemeManager.FontSizeKey(baseSize)));

    public static TextBlock Text(string text, string? classes = null, bool wrap = false, double? size = null, FontWeight? weight = null)
    {
        var block = new TextBlock
        {
            Text = text,
            TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap,
        };
        AddClasses(block, classes);
        if (size is double fontSize)
        {
            BindTextTokens(block, fontSize);
        }

        if (weight is FontWeight fontWeight)
        {
            block.FontWeight = fontWeight;
        }

        return block;
    }

    public static TextBlock Display(string text, bool wrap = true) => Text(text, "display", wrap);

    public static TextBlock Kicker(string text) => Text(text, "kicker");

    public static TextBlock Muted(string text, bool wrap = true, double? size = null) => Text(text, "muted", wrap, size);

    public static TextBlock H2(string text) => Text(text, "h2", true);

    public static TextBlock Overline(string text) => Text(text, "overline");

    public static TextBlock Mono(string text, bool wrap = false) => Text(text, "mono", wrap);

    public static TextBlock Stat(string text, bool accent = false) => Text(text, accent ? "stat stat-accent" : "stat");

    // ---------------------------------------------------------------- actions
    public static Button Btn(string text, Action click, string? classes = null, string? tip = null, string? iconPath = null)
    {
        var button = new Button { Content = BuildButtonContent(text, iconPath) };
        AddClasses(button, classes);
        if (tip is not null)
        {
            ToolTip.SetTip(button, tip);
        }

        // Accessibility: every action is keyboard-focusable and named for screen readers.
        button.IsTabStop = true;
        AutomationProperties.SetName(button, text);
        AutomationProperties.SetHelpText(button, tip ?? text);

        button.Click += async (_, _) =>
        {
            try
            {
                click();
            }
            catch (Exception exception)
            {
                // A synchronous click handler must never fail silently or take down the window.
                await ReportErrorAsync(button, text, exception);
            }
        };

        return button;
    }

    /// <summary>An action button that cannot be fired twice while work is in progress.</summary>
    public static Button BusyBtn(string text, Func<Task> click, string? classes = null, string? tip = null, string? iconPath = null)
    {
        var button = new Button { Content = BuildButtonContent(text, iconPath) };
        AddClasses(button, classes);
        if (tip is not null)
        {
            ToolTip.SetTip(button, tip);
        }

        button.IsTabStop = true;
        AutomationProperties.SetName(button, text);
        AutomationProperties.SetHelpText(button, tip ?? text);

        button.Click += async (_, _) =>
        {
            if (!button.IsEnabled)
            {
                return;
            }

            button.IsEnabled = false;
            try
            {
                await click();
            }
            catch (Exception exception)
            {
                await ReportErrorAsync(button, text, exception);
            }
            finally
            {
                button.IsEnabled = true;
            }
        };

        return button;
    }

    /// <summary>
    /// Guards an async action launched from a non-button control (pointer handler, key shortcut,
    /// palette entry). Exceptions are logged and surfaced instead of becoming unobserved tasks.
    /// </summary>
    public static async void RunGuarded(Control source, string description, Func<Task> action)
    {
        try
        {
            await action();
        }
        catch (Exception exception)
        {
            await ReportErrorAsync(source, description, exception);
        }
    }

    public static void RunGuarded(Control source, string description, Action action)
    {
        try
        {
            action();
        }
        catch (Exception exception)
        {
            _ = ReportErrorAsync(source, description, exception);
        }
    }

    private static async Task ReportErrorAsync(Control source, string description, Exception exception)
    {
        ViModManager.Core.AppLog.Error($"Action '{description}' failed.", exception);
        TopLevel? topLevel = TopLevel.GetTopLevel(source);
        if (topLevel is MainWindow window)
        {
            window.NotifyError(description, exception);
            return;
        }

        if (topLevel is Window owner)
        {
            try
            {
                await Dialogs.Info(owner, "Something went wrong",
                    $"{description} failed.\n\n{exception.Message}");
            }
            catch (Exception dialogException)
            {
                ViModManager.Core.AppLog.Error("Could not show the error dialog.", dialogException);
            }
        }
    }

    private static object BuildButtonContent(string text, string? iconPath)
    {
        if (string.IsNullOrWhiteSpace(iconPath))
        {
            return text;
        }

        var row = HStack(7);
        row.VerticalAlignment = VerticalAlignment.Center;
        row.HorizontalAlignment = HorizontalAlignment.Center;
        row.Children.Add(Icons.Vector(iconPath, 14));
        row.Children.Add(new TextBlock
        {
            Text = text,
            VerticalAlignment = VerticalAlignment.Center,
        });
        return row;
    }

    public static Button IconBtn(string text, Action click, string tip, string? classes = null)
    {
        var button = new Button { Content = text };
        AddClasses(button, "icon " + classes);
        ToolTip.SetTip(button, tip);
        button.IsTabStop = true;
        // Screen-reader name must describe the action, not just the glyph.
        AutomationProperties.SetName(button, tip);
        AutomationProperties.SetHelpText(button, tip);
        button.Click += async (_, _) =>
        {
            try
            {
                click();
            }
            catch (Exception exception)
            {
                await ReportErrorAsync(button, tip, exception);
            }
        };

        return button;
    }

    /// <summary>Icon-only action button with a centred vector glyph and a screen-reader name.</summary>
    public static Button IconButton(Control icon, Action click, string tip, string? classes = null)
    {
        var button = new Button
        {
            Content = icon,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
            Padding = new Thickness(5),
            MinWidth = 30,
            MinHeight = 30,
        };
        AddClasses(button, "icon " + classes);
        ToolTip.SetTip(button, tip);
        button.IsTabStop = true;
        AutomationProperties.SetName(button, tip);
        AutomationProperties.SetHelpText(button, tip);
        button.Click += async (_, _) =>
        {
            try
            {
                click();
            }
            catch (Exception exception)
            {
                await ReportErrorAsync(button, tip, exception);
            }
        };

        return button;
    }

    // ----------------------------------------------------------- design system
    /// <summary>Consistent page title block with a one-line subtitle and optional right-aligned actions.</summary>
    public static Control PageHeader(string title, string subtitle, Control? actions = null)
    {
        var titles = VStack(4);
        titles.Children.Add(Text(title, "h1", true));
        titles.Children.Add(Muted(subtitle, true, 12));

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        grid.Children.Add(titles);
        if (actions is not null)
        {
            actions.VerticalAlignment = VerticalAlignment.Center;
            actions.Margin = new Thickness(16, 0, 0, 0);
            Grid.SetColumn(actions, 1);
            grid.Children.Add(actions);
        }

        return grid;
    }

    public static Border StatusPill(string text, string tone = "neutral", string? iconPath = null)
    {
        var pill = new Border();
        pill.Classes.Add("status-pill");
        SetStatusPill(pill, text, tone, iconPath);
        return pill;
    }

    public static void SetStatusPill(Border pill, string text, string tone = "neutral", string? iconPath = null)
    {
        foreach (string known in new[] { "modded", "attention", "good", "danger" })
        {
            pill.Classes.Remove(known);
        }

        if (!string.IsNullOrEmpty(tone) && tone != "neutral")
        {
            pill.Classes.Add(tone);
        }

        var content = HStack(6);
        content.VerticalAlignment = VerticalAlignment.Center;
        if (!string.IsNullOrWhiteSpace(iconPath))
        {
            string brushKey = tone switch
            {
                "good" => "GoodBrush",
                "attention" => "WarnBrush",
                "danger" => "DangerBrush",
                "modded" => "AccentBrush",
                _ => "MutedBrush",
            };
            content.Children.Add(Icons.Tinted(iconPath, 12, brushKey));
        }

        content.Children.Add(Text(text, null, false, 10.5, FontWeight.Bold));
        pill.Child = content;
        AutomationProperties.SetName(pill, text);
        AutomationProperties.SetHelpText(pill, text);
    }

    public static Border Banner(string tone, string title, string text, Control? action = null)
    {
        string normalized = tone is "good" or "warn" or "danger" or "info" ? tone : "info";
        string iconPath = normalized switch
        {
            "good" => Icons.Check,
            "warn" or "danger" => Icons.Warning,
            _ => Icons.Info,
        };
        string brushKey = normalized switch
        {
            "good" => "GoodBrush",
            "warn" => "WarnBrush",
            "danger" => "DangerBrush",
            _ => "AccentBrush",
        };

        var body = VStack(2);
        body.Children.Add(Text(title, "banner-title", true));
        body.Children.Add(Text(text, "banner-text", true));

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };
        var icon = Icons.Tinted(iconPath, 16, brushKey);
        icon.Margin = new Thickness(0, 2, 11, 0);
        icon.VerticalAlignment = VerticalAlignment.Top;
        grid.Children.Add(icon);
        Grid.SetColumn(body, 1);
        grid.Children.Add(body);
        if (action is not null)
        {
            action.VerticalAlignment = VerticalAlignment.Center;
            action.Margin = new Thickness(12, 0, 0, 0);
            Grid.SetColumn(action, 2);
            grid.Children.Add(action);
        }

        var banner = new Border { Child = grid };
        banner.Classes.Add("banner");
        banner.Classes.Add($"banner-{normalized}");
        AutomationProperties.SetName(banner, $"{title}. {text}");
        return banner;
    }

    public static Control EmptyState(string iconPath, string title, string detail, params Control[] actions)
    {
        var body = VStack(8);
        body.HorizontalAlignment = HorizontalAlignment.Center;
        body.Margin = new Thickness(16, 18);

        var icon = Icons.Tinted(iconPath, 24, "MutedBrush");
        icon.HorizontalAlignment = HorizontalAlignment.Center;
        body.Children.Add(icon);

        var heading = H2(title);
        heading.HorizontalAlignment = HorizontalAlignment.Center;
        body.Children.Add(heading);

        var text = Muted(detail, true, 12);
        text.TextAlignment = TextAlignment.Center;
        text.MaxWidth = 440;
        text.HorizontalAlignment = HorizontalAlignment.Center;
        body.Children.Add(text);

        if (actions.Length > 0)
        {
            var row = HStack(8);
            row.HorizontalAlignment = HorizontalAlignment.Center;
            row.Margin = new Thickness(0, 4, 0, 0);
            foreach (Control action in actions)
            {
                row.Children.Add(action);
            }

            body.Children.Add(row);
        }

        return new Border { Child = body, Classes = { "inset" } };
    }

    public static TabStrip Tabs(IReadOnlyList<string> labels, int selected = 0, Action<int>? onSelect = null, string name = "Pages") =>
        new(labels, selected, onSelect, name);

    public static Border KeyCap(string keys) =>
        new()
        {
            Child = Mono(keys),
            Classes = { "keycap" },
        };

    public static Control ShortcutHint(string keys, string label)
    {
        var row = HStack(10);
        row.VerticalAlignment = VerticalAlignment.Center;
        var cap = KeyCap(keys);
        cap.MinWidth = 74;
        var capText = (TextBlock)cap.Child!;
        capText.HorizontalAlignment = HorizontalAlignment.Center;
        row.Children.Add(cap);
        var text = Text(label, null, true, 12);
        text.VerticalAlignment = VerticalAlignment.Center;
        row.Children.Add(text);
        return row;
    }

    /// <summary>Label + optional help text wrapper that names and describes the inner control.</summary>
    public static StackPanel FormField(string label, string? help, Control control)
    {
        var body = VStack(6);
        var heading = Text(label, null, true, 12.5, FontWeight.SemiBold);
        body.Children.Add(heading);
        if (!string.IsNullOrWhiteSpace(help))
        {
            body.Children.Add(Muted(help, true, 11));
        }

        body.Children.Add(control);
        AutomationProperties.SetName(control, label);
        AutomationProperties.SetHelpText(control, string.IsNullOrWhiteSpace(help) ? label : help);
        return body;
    }

    /// <summary>Accessible switch with a screen-reader name.</summary>
    public static ToggleSwitch Toggle(string name, bool isChecked, Action<bool>? changed = null, string? help = null, string onContent = "On", string offContent = "Off")
    {
        var toggle = new ToggleSwitch
        {
            IsChecked = isChecked,
            OnContent = onContent,
            OffContent = offContent,
            VerticalAlignment = VerticalAlignment.Center,
            IsTabStop = true,
        };
        AutomationProperties.SetName(toggle, name);
        AutomationProperties.SetHelpText(toggle, help ?? name);
        if (changed is not null)
        {
            toggle.IsCheckedChanged += (_, _) => changed(toggle.IsChecked == true);
        }

        return toggle;
    }

    /// <summary>Accessible slider with a screen-reader name and help text.</summary>
    public static Slider Slider(string name, double minimum, double maximum, double value, Action<double>? changed = null, string? help = null, double tickFrequency = 0, bool snapToTick = false)
    {
        var slider = new Slider
        {
            Minimum = minimum,
            Maximum = maximum,
            Value = Math.Clamp(value, minimum, maximum),
            TickFrequency = tickFrequency > 0 ? tickFrequency : 1,
            IsSnapToTickEnabled = snapToTick,
            IsTabStop = true,
        };
        AutomationProperties.SetName(slider, name);
        AutomationProperties.SetHelpText(slider, help ?? name);
        if (changed is not null)
        {
            slider.ValueChanged += (_, args) => changed(args.NewValue);
        }

        return slider;
    }

    /// <summary>Two-column detail facts table (label + text value).</summary>
    public static Grid PropertyGrid(IEnumerable<(string Label, string Value)> rows) =>
        PropertyGrid(rows.Select(row => (row.Label, (Control)Text(row.Value, null, true, 12.5))));

    /// <summary>Two-column detail facts table (label + control).</summary>
    public static Grid PropertyGrid(IEnumerable<(string Label, Control Value)> rows)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
        int index = 0;
        foreach (var (label, value) in rows)
        {
            var labelBlock = Muted(label, true, 11.5);
            labelBlock.MinWidth = 150;
            labelBlock.Margin = new Thickness(0, 0, 16, 8);
            labelBlock.VerticalAlignment = VerticalAlignment.Top;
            Grid.SetRow(labelBlock, index);
            grid.Children.Add(labelBlock);

            value.Margin = new Thickness(0, 0, 0, 8);
            Grid.SetColumn(value, 1);
            Grid.SetRow(value, index);
            grid.Children.Add(value);
            index++;
        }

        grid.RowDefinitions = new RowDefinitions(string.Join(",", Enumerable.Repeat("Auto", Math.Max(1, index))));
        return grid;
    }

    // ---------------------------------------------------------------- surface
    public static Border Badge(string text, string? variant = null)
    {
        var border = new Border
        {
            Child = Text(text, "tag"),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 6, 4),
        };
        border.Classes.Add(variant is null ? "badge" : $"badge-{variant}");
        return border;
    }

    public static Border AccentMark()
    {
        var mark = new Border();
        mark.Classes.Add("accent-mark");
        return mark;
    }

    public static Border Panel(Control child, string classes = "panel", Thickness? padding = null)
    {
        var border = new Border { Child = child };
        AddClasses(border, classes);
        if (padding is Thickness value)
        {
            border.Padding = value;
        }

        return border;
    }

    public static Border Inset(Control child, Thickness? padding = null)
    {
        var border = new Border { Child = child };
        border.Classes.Add("inset");
        if (padding is Thickness value)
        {
            border.Padding = value;
        }

        return border;
    }

    public static Border Rule(double top = 0, double bottom = 0) => new()
    {
        Classes = { "rule" },
        Margin = new Thickness(0, top, 0, bottom),
    };

    public static Border AccentRule(double top = 0, double bottom = 0) => new()
    {
        Classes = { "accent-rule" },
        Margin = new Thickness(0, top, 0, bottom),
    };

    public static StackPanel SectionHeader(string title, string? meta = null)
    {
        var header = VStack(6);
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };

        var heading = H2(title);
        heading.VerticalAlignment = VerticalAlignment.Center;
        row.Children.Add(heading);

        if (!string.IsNullOrWhiteSpace(meta))
        {
            var note = Muted(meta, true, 11.5);
            note.VerticalAlignment = VerticalAlignment.Center;
            note.HorizontalAlignment = HorizontalAlignment.Right;
            note.Margin = new Thickness(16, 0, 0, 0);
            Grid.SetColumn(note, 1);
            row.Children.Add(note);
        }

        header.Children.Add(row);
        header.Children.Add(Rule(4, 6));
        return header;
    }

    public static StackPanel VStack(double spacing = 8) => new() { Spacing = spacing };

    public static StackPanel HStack(double spacing = 8) => new()
    {
        Spacing = spacing,
        Orientation = Orientation.Horizontal,
    };

    public static TextBox Field(string watermark, string? text = null)
    {
        var field = new TextBox
        {
            Watermark = watermark,
            Text = text ?? "",
            IsTabStop = true,
        };
        AutomationProperties.SetName(field, watermark);
        AutomationProperties.SetHelpText(field, watermark);
        return field;
    }

    public static TextBox Readout(string watermark, double height = 480)
    {
        var readout = new TextBox
        {
            IsReadOnly = true,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.NoWrap,
            Classes = { "readout" },
            Height = height,
            Watermark = watermark,
            IsTabStop = true,
        };
        AutomationProperties.SetName(readout, watermark);
        AutomationProperties.SetHelpText(readout, watermark);
        return readout;
    }

    public static TextBox Search(string watermark, Action<string> changed)
    {
        var box = new TextBox { Watermark = watermark, IsTabStop = true };
        AutomationProperties.SetName(box, watermark);
        AutomationProperties.SetHelpText(box, watermark);
        box.TextChanged += (_, _) => changed(box.Text ?? "");
        return box;
    }

    public static ComboBox Drop(IEnumerable<string> items, string selected, Action<string> changed, string? name = null)
    {
        var list = items.ToList();
        var combo = new ComboBox
        {
            ItemsSource = list,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            IsTabStop = true,
        };
        combo.SelectedItem = list.Contains(selected) ? selected : list.FirstOrDefault() ?? "";
        AutomationProperties.SetName(combo, name ?? (list.Count > 0 ? $"Choose from {list.Count} options" : "Selection"));
        AutomationProperties.SetHelpText(combo, name ?? "Use Up and Down to change the selected option.");
        combo.SelectionChanged += (_, _) =>
        {
            if (combo.SelectedItem is string value)
            {
                changed(value);
            }
        };
        return combo;
    }

    public static Border Swatch(string hex, double size = 36)
    {
        var border = new Border
        {
            Width = size,
            Height = size,
            CornerRadius = new CornerRadius(size * 0.28),
            BorderThickness = new Thickness(1.5),
            BorderBrush = Brush("LineStrongBrush"),
            VerticalAlignment = VerticalAlignment.Center,
        };
        SetSwatch(border, hex);
        return border;
    }

    public static void SetSwatch(Border border, string hex)
    {
        border.Background = Color.TryParse(hex, out Color color)
            ? new SolidColorBrush(color)
            : new SolidColorBrush(Colors.Transparent);
    }

    public static void AddClasses(StyledElement element, string? classes)
    {
        if (classes is null)
        {
            return;
        }

        foreach (string name in classes.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            element.Classes.Add(name);
        }
    }

    public static void Clear(StackPanel panel) => panel.Children.Clear();

    public static void Clear(WrapPanel panel) => panel.Children.Clear();
}
