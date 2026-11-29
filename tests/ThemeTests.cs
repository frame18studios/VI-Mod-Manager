using System.Linq;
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
}
