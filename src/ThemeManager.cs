using System;
using System.Collections.Generic;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using ViModManager.Models;

namespace ViModManager;

public sealed record ThemePresetInfo(
    string Name,
    string Tagline,
    string Accent,
    string AccentAlt,
    string Background,
    string Surface,
    string Panel,
    string Text,
    string Muted);

/// <summary>Applies the customizable palette, gradient surfaces, corner roundness, and type scale at runtime.</summary>
public static class ThemeManager
{
    /// <summary>Raised after a palette is applied, so window chrome and other surfaces can follow.</summary>
    public static event Action? ThemeChanged;

    public static readonly IReadOnlyList<ThemePresetInfo> Presets = new ThemePresetInfo[]
    {
        new("Aurora", "Violet core, cyan rim", "#8b5cf6", "#22d3ee", "#07080e", "#0c0e17", "#12141f", "#f4f6fc", "#98a0b8"),
        new("Pink", "Hot pink & violet", "#ff5ca8", "#b833ff", "#120a12", "#1b1019", "#261725", "#fff5fa", "#c9a9bd"),
        new("Ember", "Charcoal & molten amber", "#ff8a3d", "#ff3d6e", "#120d0b", "#1a1310", "#231a15", "#fff3ea", "#c2a795"),
        new("Tide", "Deep sea & electric aqua", "#22d3ee", "#6366f1", "#06101a", "#0b1826", "#122233", "#eefaff", "#93b3c9"),
        new("Verdant", "Forest & lime", "#34d399", "#a3e635", "#07110d", "#0c1913", "#12241a", "#f0fdf6", "#95b8a6"),
        new("Rosewood", "Muted wine & blush", "#f43f5e", "#fb923c", "#120a0d", "#1a1015", "#24161d", "#fdf2f5", "#c2a2ae"),
        new("Paper", "Warm ivory light theme", "#c83b74", "#7c3aed", "#f2eef1", "#fbf8fa", "#ffffff", "#1e1720", "#6e6170"),
        new("High contrast", "Black, white and focus yellow", "#ffe14d", "#7ee787", "#000000", "#0b0b0b", "#141414", "#ffffff", "#d6d6d6"),
    };

    public static readonly string[] CornerStyles = { "Sharp", "Balanced", "Rounded", "Soft" };
    public static readonly string[] Densities = { "Comfortable", "Compact" };

    public const double ScaleReference = 13d;
    public const double MinFontSize = 10d;
    public const double MaxFontSize = 16d;

    /// <summary>
    /// Explicit size curve: a source style basis (8-36) maps to a larger, hand-tuned basis. A table
    /// is used instead of a multiplier so small text gets proportionally more lift while headings
    /// keep their own sizes.
    /// </summary>
    private static readonly (double Basis, double Size)[] TypeAnchors =
    {
        (8, 13.5), (10, 15.5), (11, 16.5), (12, 17.5), (13, 18.5), (14, 19.5),
        (15, 21), (16, 22), (18, 24.5), (20, 27), (22, 29.5), (24, 32),
        (26, 34.5), (29, 38), (31, 40.5), (36, 46),
    };

    /// <summary>Hand-tuned display size for a source style basis.</summary>
    public static double RemapBasis(double basis)
    {
        if (basis <= TypeAnchors[0].Basis)
        {
            return TypeAnchors[0].Size;
        }

        for (int index = 1; index < TypeAnchors.Length; index++)
        {
            if (basis > TypeAnchors[index].Basis)
            {
                continue;
            }

            var (fromBasis, fromSize) = TypeAnchors[index - 1];
            var (toBasis, toSize) = TypeAnchors[index];
            double t = (basis - fromBasis) / (toBasis - fromBasis);
            return Math.Round((fromSize + (toSize - fromSize) * t) * 2d) / 2d;
        }

        return TypeAnchors[^1].Size;
    }

    /// <summary>Resulting body text size for the slider value, used by the settings label.</summary>
    public static double EffectiveBodySize(double fontSize) =>
        Math.Round(RemapBasis(13) * ScaleFor(fontSize) * 2d) / 2d;

    private static byte Alpha(double alpha) => (byte)Math.Round(Math.Clamp(alpha, 0, 1) * 255);

    /// <summary>Multiplier applied to every base type size for the chosen text size.</summary>
    public static double ScaleFor(double fontSize) =>
        Math.Clamp(fontSize, MinFontSize, MaxFontSize) / ScaleReference;

    /// <summary>Scaled font size for a base (13 px reference) size. Pure so it is unit-testable.</summary>
    public static double ScaleFont(double baseSize, double fontSize) =>
        Math.Round(baseSize * ScaleFor(fontSize) * 2d) / 2d;

    public static string FontSizeKey(double baseSize) =>
        "FontSize_" + baseSize.ToString("0.#", CultureInfo.InvariantCulture);

    public static string LineHeightKey(double baseSize) =>
        "LineHeight_" + baseSize.ToString("0.#", CultureInfo.InvariantCulture);

    /// <summary>
    /// Publishes the type-scale tokens as application resources. Controls bind to these keys, so
    /// controls created after a text-size change scale immediately without a visual-tree walk.
    /// </summary>
    public static void ApplyTypeScale(double fontSize)
    {
        if (Application.Current is not { } app)
        {
            return;
        }

        double scale = ScaleFor(fontSize);
        double Scaled(double basis) => Math.Round(RemapBasis(basis) * scale * 2d) / 2d;

        SetToken(app, "FontDisplay", Scaled(29));
        SetToken(app, "FontDisplayLine", Scaled(44));
        SetToken(app, "FontH1", Scaled(22));
        SetToken(app, "FontH1Line", Scaled(34));
        SetToken(app, "FontH2", Scaled(15));
        SetToken(app, "FontH2Line", Scaled(25));
        SetToken(app, "FontStat", Scaled(31));
        SetToken(app, "FontStatLine", Scaled(45));
        SetToken(app, "FontBody", Scaled(13));
        SetToken(app, "FontBodyLine", Scaled(20));
        SetToken(app, "FontSmall", Scaled(12));
        SetToken(app, "FontSmallLine", Scaled(19));
        SetToken(app, "FontCaption", Scaled(10.5));
        SetToken(app, "FontCaptionLine", Scaled(16));
        SetToken(app, "FontMono", Scaled(11.5));
        SetToken(app, "FontMonoLine", Scaled(17));
        app.Resources["BaseFontSize"] = Scaled(13);

        // Helper-created text passes any base size from 8 to 36 in half-point steps; publishing
        // each key means those sizes follow the scale too (including rebuilt list rows).
        for (double basis = 8; basis <= 36; basis += 0.5)
        {
            SetToken(app, FontSizeKey(basis), Scaled(basis));
            SetToken(app, LineHeightKey(basis), Math.Round(RemapBasis(basis) * scale * 1.52 * 2d) / 2d);
        }
    }

    private static void SetToken(Application app, string key, double value) =>
        app.Resources[key] = value;

    /// <summary>Resolved colours for one theme, including contrast-safe semantic colours.</summary>
    public sealed record ThemePalette(
        Color Background,
        Color Surface,
        Color Panel,
        Color Text,
        Color Muted,
        Color Accent,
        Color AccentAlt,
        Color OnAccent,
        Color Danger,
        Color Good,
        Color Warn);

    public static ThemePalette PaletteFor(ThemePresetInfo preset) =>
        BuildPalette(preset.Background, preset.Surface, preset.Panel, preset.Text, preset.Muted,
            preset.Accent, preset.AccentAlt);

    public static ThemePalette PaletteFor(AppSettings settings) =>
        BuildPalette(settings.Background, settings.Surface, settings.Panel, settings.Text, settings.Muted,
            settings.Accent, settings.Accent2);

    /// <summary>Black or white, whichever reads better on the accent colour.</summary>
    public static Color OnAccentFor(Color accent) =>
        Contrast(accent, Colors.Black) >= Contrast(accent, Colors.White) ? Colors.Black : Colors.White;

    /// <summary>WCAG 2.x contrast ratio between two opaque colours.</summary>
    public static double Contrast(Color first, Color second)
    {
        double a = RelativeLuminance(first);
        double b = RelativeLuminance(second);
        double lighter = Math.Max(a, b);
        double darker = Math.Min(a, b);
        return (lighter + 0.05) / (darker + 0.05);
    }

    private static double RelativeLuminance(Color color)
    {
        static double Channel(byte value)
        {
            double channel = value / 255.0;
            return channel <= 0.03928 ? channel / 12.92 : Math.Pow((channel + 0.055) / 1.055, 2.4);
        }

        return 0.2126 * Channel(color.R) + 0.7152 * Channel(color.G) + 0.0722 * Channel(color.B);
    }

    private static ThemePalette BuildPalette(
        string backgroundHex,
        string surfaceHex,
        string panelHex,
        string textHex,
        string mutedHex,
        string accentHex,
        string accentAltHex)
    {
        Color background = Parse(backgroundHex, "#120a12");
        Color accent = Parse(accentHex, "#ff5ca8");
        Color muted = Parse(mutedHex, "#c9a9bd");
        return new ThemePalette(
            background,
            Parse(surfaceHex, "#1b1019"),
            Parse(panelHex, "#261725"),
            Parse(textHex, "#fff5fa"),
            Mix(muted, background, 0.05),
            accent,
            Parse(accentAltHex, "#b833ff"),
            OnAccentFor(accent),
            EnsureContrast(Parse("#ff6b8b", "#ff6b8b"), background, 4.5),
            EnsureContrast(Parse("#4ade80", "#4ade80"), background, 4.5),
            EnsureContrast(Parse("#fbbf24", "#fbbf24"), background, 4.5));
    }

    /// <summary>Moves a semantic colour toward black/white until it reads on the background.</summary>
    private static Color EnsureContrast(Color color, Color background, double minimum)
    {
        bool darken = Luminance(background) > 0.5;
        Color candidate = color;
        for (int step = 0; step < 24 && Contrast(candidate, background) < minimum; step++)
        {
            candidate = Mix(candidate, darken ? Colors.Black : Colors.White, 0.1);
        }

        return candidate;
    }

    public static void Apply(AppSettings settings)
    {
        ThemePalette palette = PaletteFor(settings);
        Color background = palette.Background;
        Color surface = palette.Surface;
        Color panel = palette.Panel;
        Color text = palette.Text;
        Color muted = palette.Muted;
        Color accent = palette.Accent;
        Color accentAlt = palette.AccentAlt;
        Color danger = palette.Danger;
        Color good = palette.Good;
        Color warn = palette.Warn;

        bool light = Luminance(background) > 0.55;

        Set("BgBrush", background);
        Set("SurfaceBrush", surface);
        Set("PanelBrush", panel);
        Set("LogoContainerBrush", Mix(panel, accent, light ? 0.16 : 0.34));
        Set("PanelHoverBrush", Mix(panel, accent, light ? 0.08 : 0.14));
        Set("FieldBrush", light ? Mix(surface, Colors.Black, 0.04) : Mix(surface, Colors.Black, 0.24));
        Set("InsetBrush", light ? Mix(background, Colors.Black, 0.05) : Mix(background, Colors.Black, 0.30));
        Set("TextBrush", text);
        Set("MutedBrush", muted);
        Set("AccentBrush", accent);
        Set("Accent2Brush", accentAlt);
        Set("AccentHoverBrush", Mix(accent, Colors.White, 0.18));
        Set("AccentPressedBrush", Mix(accent, Colors.Black, 0.20));
        Set("AccentSoftBrush", accent, light ? 0.13 : 0.17);
        Set("AccentSofterBrush", accent, light ? 0.06 : 0.09);
        Set("AccentLineBrush", accent, 0.42);
        Set("AccentGlowBrush", accentAlt, light ? 0.10 : 0.16);
        Set("OnAccentBrush", palette.OnAccent);
        Set("LineBrush", text, light ? 0.10 : 0.09);
        Set("LineStrongBrush", text, light ? 0.22 : 0.20);
        Set("DangerBrush", danger);
        Set("DangerSoftBrush", danger, 0.15);
        Set("GoodBrush", good);
        Set("GoodSoftBrush", good, 0.14);
        Set("WarnBrush", warn);
        Set("WarnSoftBrush", warn, 0.15);

        if (Application.Current is { } app)
        {
            app.RequestedThemeVariant = light ? Avalonia.Styling.ThemeVariant.Light : Avalonia.Styling.ThemeVariant.Dark;

            app.Resources["HeroBrush"] = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
                GradientStops = new GradientStops
                {
                    new GradientStop(Mix(panel, accent, light ? 0.12 : 0.20), 0),
                    new GradientStop(Mix(panel, surface, 0.55), 0.55),
                    new GradientStop(Mix(panel, accentAlt, light ? 0.08 : 0.12), 1),
                },
            };

            app.Resources["AccentGradientBrush"] = settings.AccentGradient
                ? new LinearGradientBrush
                {
                    StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                    EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
                    GradientStops = new GradientStops
                    {
                        new GradientStop(accent, 0),
                        new GradientStop(Mix(accent, accentAlt, 0.55), 0.55),
                        new GradientStop(accentAlt, 1),
                    },
                }
                : new SolidColorBrush(accent);

            if (settings.AccentGradient)
            {
                // A soft accent wash behind the whole window; it falls back to the flat
                // background when the toggle is off.
                app.Resources["BgBrush"] = new LinearGradientBrush
                {
                    StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                    EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
                    GradientStops = new GradientStops
                    {
                        new GradientStop(background, 0),
                        new GradientStop(Mix(background, accent, light ? 0.05 : 0.12), 0.55),
                        new GradientStop(Mix(background, accentAlt, light ? 0.04 : 0.09), 1),
                    },
                };
            }

            ApplyTypeScale(settings.FontSize);

            (double sidebar, double hero, double panelR, double card, double control, double chip) = settings.CornerStyle switch
            {
                "Sharp" => (8d, 8d, 6d, 6d, 5d, 4d),
                "Balanced" => (14d, 14d, 12d, 10d, 8d, 6d),
                "Soft" => (26d, 26d, 22d, 18d, 15d, 12d),
                _ => (22d, 22d, 18d, 15d, 12d, 9d), // "Rounded"
            };

            app.Resources["SidebarRadius"] = new CornerRadius(sidebar);
            app.Resources["HeroRadius"] = new CornerRadius(hero);
            app.Resources["PanelRadius"] = new CornerRadius(panelR);
            app.Resources["CardRadius"] = new CornerRadius(card);
            app.Resources["ControlRadius"] = new CornerRadius(control);
            app.Resources["ChipRadius"] = new CornerRadius(chip);
        }

        ThemeChanged?.Invoke();
    }

    public static void ApplyPreset(AppSettings settings, ThemePresetInfo preset)
    {
        settings.ThemePreset = preset.Name;
        settings.Accent = preset.Accent;
        settings.Accent2 = preset.AccentAlt;
        settings.Background = preset.Background;
        settings.Surface = preset.Surface;
        settings.Panel = preset.Panel;
        settings.Text = preset.Text;
        settings.Muted = preset.Muted;
    }

    private static void Set(string key, Color color, double? alpha = null)
    {
        if (Application.Current is { } app)
        {
            app.Resources[key] = new SolidColorBrush(alpha is null ? color : WithAlpha(color, alpha.Value));
        }
    }

    private static Color WithAlpha(Color color, double alpha) =>
        Color.FromArgb(Alpha(alpha), color.R, color.G, color.B);

    private static double Luminance(Color color) =>
        (0.299 * color.R + 0.587 * color.G + 0.114 * color.B) / 255.0;

    private static Color Parse(string? value, string fallback) =>
        Color.TryParse(value, out Color parsed) ? parsed : Color.Parse(fallback);

    private static Color Mix(Color first, Color second, double amount)
    {
        amount = Math.Clamp(amount, 0, 1);
        return Color.FromArgb(
            255,
            (byte)Math.Round(first.R + (second.R - first.R) * amount),
            (byte)Math.Round(first.G + (second.G - first.G) * amount),
            (byte)Math.Round(first.B + (second.B - first.B) * amount));
    }
}
