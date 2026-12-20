using System.Linq;
using Avalonia.Media;
using ViModManager.Models;
using Xunit;

namespace ViModManager.Tests;

public sealed class ThemeTests
{
    [Fact]
    public void PinkIsTheDefaultPresetAndIsAvailableInTheSelector()
    {
        var settings = new AppSettings();

        Assert.Equal("Pink", settings.ThemePreset);
        Assert.Contains(ThemeManager.Presets, preset => preset.Name == "Pink");
        Assert.Equal(settings.Accent, ThemeManager.Presets.Single(preset => preset.Name == "Pink").Accent);
        Assert.Equal(settings.Accent2, ThemeManager.Presets.Single(preset => preset.Name == "Pink").AccentAlt);
    }

    [Fact]
    public void ResetColorsRestoresPinkInsteadOfThePreviousVioletDefault()
    {
        var settings = new AppSettings
        {
            ThemePreset = "Custom",
            Accent = "#000000",
            Background = "#ffffff",
        };

        settings.ResetColors();

        Assert.Equal("Pink", settings.ThemePreset);
        Assert.Equal("#ff5ca8", settings.Accent);
        Assert.Equal("#120a12", settings.Background);
    }

    [Fact]
    public void EveryPresetMeetsWcagAaForTextAndUiColours()
    {
        foreach (ThemePresetInfo preset in ThemeManager.Presets)
        {
            ThemeManager.ThemePalette palette = ThemeManager.PaletteFor(preset);
            AssertContrast(preset.Name, "text/background", palette.Text, palette.Background, 4.5);
            AssertContrast(preset.Name, "muted/surface", palette.Muted, palette.Surface, 4.5);
            AssertContrast(preset.Name, "on-accent/accent", palette.OnAccent, palette.Accent, 4.5);
            AssertContrast(preset.Name, "danger/background", palette.Danger, palette.Background, 4.5);
            AssertContrast(preset.Name, "accent/background (focus ring)", palette.Accent, palette.Background, 3.0);
            AssertContrast(preset.Name, "accent/panel (focus ring)", palette.Accent, palette.Panel, 3.0);
        }
    }

    private static void AssertContrast(
        string preset,
        string pair,
        Color foreground,
        Color background,
        double minimum)
    {
        double ratio = ThemeManager.Contrast(foreground, background);
        Assert.True(ratio >= minimum, $"{preset}: {pair} is {ratio:0.00}:1, below {minimum:0.0}:1");
    }
}
