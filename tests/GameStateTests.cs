using System;
using System.Linq;
using ViModManager.Core;
using ViModManager.Models;
using Xunit;

namespace ViModManager.Tests;

public sealed class GameStateTests
{
    private static GameStateInputs Clean(
        string? targetPath = @"C:\Games\Target",
        int enabled = 2,
        int deployed = 0,
        string? appliedProfile = "Default",
        bool hasGameFolder = true,
        bool gameDetected = true,
        bool gameRunning = false,
        bool loaderInstalled = false,
        bool loaderValid = true,
        bool loaderProbe = false,
        bool loaderSafe = false,
        System.Collections.Generic.IReadOnlyList<string>? profileNames = null) => new(
        targetPath,
        TargetExists: true,
        TargetAllowed: true,
        appliedProfile,
        ModCount: 3,
        EnabledCount: enabled,
        DeployedCount: deployed,
        DriftedCount: 0,
        MissingArchiveCount: 0,
        UnresolvedConflictCount: 0,
        MissingDependencyCount: 0,
        LowSpaceCount: 0,
        HasGameFolder: hasGameFolder,
        GameDetected: gameDetected,
        GameRunning: gameRunning,
        LoaderInstalled: loaderInstalled,
        LoaderValid: loaderValid,
        LoaderProbeMode: loaderProbe,
        LoaderSafeMode: loaderSafe,
        ProfileNames: profileNames);

    [Fact]
    public void CleanWorkspaceWithNothingDeployedIsVanillaAndModdedOnceDeployed()
    {
        var vanilla = GameState.From(Clean(deployed: 0));
        Assert.Equal(DeploymentState.Vanilla, vanilla.Deployment);
        Assert.Equal("VANILLA", vanilla.StatusText);
        Assert.Equal("neutral", vanilla.StatusTone);
        Assert.Equal(TargetState.Ready, vanilla.Target);
        Assert.Empty(vanilla.AttentionReasons);

        var modded = GameState.From(Clean(deployed: 2));
        Assert.Equal(DeploymentState.Modded, modded.Deployment);
        Assert.Equal("MODDED", modded.StatusText);
        Assert.Equal("modded", modded.StatusTone);
        Assert.Equal(2, modded.DeployedCount);
        Assert.Equal(2, modded.EnabledCount);
    }

    [Theory]
    [InlineData(1, 0, 0, 0, 0)]
    [InlineData(0, 1, 0, 0, 0)]
    [InlineData(0, 0, 1, 0, 0)]
    [InlineData(0, 0, 0, 1, 0)]
    [InlineData(0, 0, 0, 0, 1)]
    public void AnyAttentionConditionOverridesModdedOrVanilla(
        int drift, int missingArchives, int conflicts, int missingDeps, int lowSpace)
    {
        var inputs = Clean(deployed: 2) with
        {
            DriftedCount = drift,
            MissingArchiveCount = missingArchives,
            UnresolvedConflictCount = conflicts,
            MissingDependencyCount = missingDeps,
            LowSpaceCount = lowSpace,
        };

        var state = GameState.From(inputs);

        Assert.Equal(DeploymentState.NeedsAttention, state.Deployment);
        Assert.Equal("NEEDS ATTENTION", state.StatusText);
        Assert.Equal("attention", state.StatusTone);
        Assert.True(state.NeedsAttention);
        Assert.Single(state.AttentionReasons);
    }

    [Fact]
    public void TargetFolderStatesFloorToUnsetMissingAndReady()
    {
        Assert.Equal(TargetState.Unset, GameState.From(Clean(targetPath: "") with { TargetExists = false }).Target);
        Assert.Equal(TargetState.Unset, GameState.From(Clean(targetPath: null) with { TargetExists = false }).Target);

        var missing = GameState.From(Clean() with { TargetExists = false });
        Assert.Equal(TargetState.Missing, missing.Target);
        Assert.Equal(DeploymentState.NeedsAttention, missing.Deployment);
        Assert.Contains(missing.AttentionReasons, reason => reason.Contains("missing", StringComparison.OrdinalIgnoreCase));

        var blocked = GameState.From(Clean() with { TargetAllowed = false });
        Assert.Equal(TargetState.Ready, blocked.Target);
        Assert.Equal(DeploymentState.NeedsAttention, blocked.Deployment);
    }

    [Fact]
    public void AppliedProfileFallsBackToCustomSelectionWhenUnknownOrEmpty()
    {
        Assert.Equal("Default", GameState.From(Clean(appliedProfile: "Default", profileNames: new[] { "Default" })).Profile);
        Assert.Equal("default", GameState.From(Clean(appliedProfile: " default ", profileNames: new[] { "Default" })).Profile);
        Assert.Equal(GameState.CustomSelection, GameState.From(Clean(appliedProfile: "")).Profile);
        Assert.Equal(GameState.CustomSelection, GameState.From(Clean(appliedProfile: null)).Profile);
        Assert.Equal(GameState.CustomSelection,
            GameState.From(Clean(appliedProfile: "Deleted", profileNames: new[] { "Default" })).Profile);
    }

    [Fact]
    public void GameModeReportsDetectionRunningLoaderAndProbeStates()
    {
        Assert.Equal(GameMode.NotConfigured, GameState.From(Clean(hasGameFolder: false, gameDetected: false)).Game);
        Assert.Equal(GameMode.NotConfigured, GameState.From(Clean(gameDetected: false)).Game);
        Assert.Equal(GameMode.Detected, GameState.From(Clean()).Game);
        Assert.Equal(GameMode.Running, GameState.From(Clean(gameRunning: true, loaderInstalled: true)).Game);
        Assert.Equal(GameMode.LoaderOff, GameState.From(Clean(loaderInstalled: true, loaderValid: false)).Game);
        Assert.Equal(GameMode.Probe, GameState.From(Clean(loaderInstalled: true, loaderProbe: true)).Game);
        Assert.Equal(GameMode.Probe, GameState.From(Clean(loaderInstalled: true, loaderSafe: true)).Game);
        Assert.Equal(GameMode.Load, GameState.From(Clean(loaderInstalled: true, loaderProbe: false)).Game);
    }

    [Fact]
    public void LatestSaveBackupAgeIsCarriedThrough()
    {
        var age = TimeSpan.FromHours(3);
        Assert.Equal(age, GameState.From(Clean() with { LatestSaveBackupAge = age }).LatestSaveBackupAge);
        Assert.Null(GameState.From(Clean()).LatestSaveBackupAge);
    }

    [Fact]
    public void CopyTextsReflectCountsAndState()
    {
        var modded = GameState.From(Clean(enabled: 3, deployed: 2));
        Assert.Equal("2 deployed · 3 enabled", modded.DeploymentText);
        Assert.Equal("Profile: Default", modded.ProfileText);
        Assert.Equal("Target folder ready", modded.TargetText);

        var vanilla = GameState.From(Clean(enabled: 1, deployed: 0));
        Assert.Equal("1 enabled · nothing deployed", vanilla.DeploymentText);
        Assert.Equal("No target folder", GameState.From(Clean(targetPath: "")).TargetText);
        Assert.Equal("Game folder not detected", GameState.From(Clean(hasGameFolder: false)).GameText);
        Assert.Equal("Game detected in game folder", GameState.From(Clean()).GameText);
    }
}

public sealed class WorkspaceSettingsTests
{
    [Fact]
    public void FirstRunShowsOnlyWhenNeverCompletedAndNoTargetIsSet()
    {
        var settings = new AppSettings();
        Assert.True(settings.ShouldShowFirstRun());

        settings.TargetPath = @"C:\Games\Target";
        Assert.False(settings.ShouldShowFirstRun());

        settings.TargetPath = "";
        settings.FirstRunCompleted = true;
        Assert.False(settings.ShouldShowFirstRun());
    }

    [Fact]
    public void SavedGameFoldersAreDeduplicatedCappedAndForgettable()
    {
        var settings = new AppSettings();
        for (int index = 0; index < 14; index++)
        {
            settings.RememberGameFolder($"C:/games/install-{index}");
        }

        Assert.Equal(12, settings.SavedGameFolders.Count);
        Assert.Equal("C:/games/install-13", settings.SavedGameFolders[0]);
        Assert.DoesNotContain("C:/games/install-0", settings.SavedGameFolders);

        settings.RememberGameFolder("c:/games/INSTALL-13");
        Assert.Equal(12, settings.SavedGameFolders.Count);
        Assert.Equal("c:/games/INSTALL-13", settings.SavedGameFolders[0]);

        settings.ForgetGameFolder("C:/games/install-13");
        Assert.Equal(11, settings.SavedGameFolders.Count);
    }

    [Fact]
    public void NormalizeClampsWindowAndLibraryLayout()
    {
        var settings = new AppSettings
        {
            WindowWidth = 100,
            WindowHeight = double.NaN,
            WindowX = double.PositiveInfinity,
            WindowY = 120,
            LibraryListWidth = 5000,
            LibraryTab = "Other",
            LibrarySort = "Bogus",
            LibraryStatusFilter = "Bogus",
            LibraryKindFilter = "  ",
            LibrarySearch = null!,
            GamePath = "  C:\\Game  ",
            LauncherPath = "  C:\\Launcher\\vodka.exe  ",
            AppliedProfile = "  Default ",
            SaveFolder = "  C:\\Saves  ",
        };

        settings.Normalize();

        Assert.Equal(AppSettings.MinWindowWidth, settings.WindowWidth);
        Assert.Equal(AppSettings.DefaultWindowHeight, settings.WindowHeight);
        Assert.Equal(double.NaN, settings.WindowX);
        Assert.Equal(120, settings.WindowY);
        Assert.Equal(AppSettings.MaxLibraryListWidth, settings.LibraryListWidth);
        Assert.Equal("Library", settings.LibraryTab);
        Assert.Equal("Load order", settings.LibrarySort);
        Assert.Equal("All", settings.LibraryStatusFilter);
        Assert.Equal("All", settings.LibraryKindFilter);
        Assert.Equal("", settings.LibrarySearch);
        Assert.Equal(@"C:\Game", settings.GamePath);
        Assert.Equal(@"C:\Launcher\vodka.exe", settings.LauncherPath);
        Assert.Equal("Default", settings.AppliedProfile);
        Assert.Equal(@"C:\Saves", settings.SaveFolder);
    }

    [Fact]
    public void NormalizeAcceptsKnownLibraryLayoutValues()
    {
        var settings = new AppSettings
        {
            WindowWidth = 1500,
            WindowHeight = 900,
            LibraryListWidth = 400,
            LibraryTab = "Files",
            LibrarySort = "Name",
            LibraryStatusFilter = "Deployed",
            LibraryKindFilter = "Texture",
            LibrarySearch = "armor",
            WindowMaximized = true,
        };

        settings.Normalize();

        Assert.Equal(1500, settings.WindowWidth);
        Assert.Equal(900, settings.WindowHeight);
        Assert.Equal(400, settings.LibraryListWidth);
        Assert.Equal("Files", settings.LibraryTab);
        Assert.Equal("Name", settings.LibrarySort);
        Assert.Equal("Deployed", settings.LibraryStatusFilter);
        Assert.Equal("Texture", settings.LibraryKindFilter);
        Assert.Equal("armor", settings.LibrarySearch);
        Assert.True(settings.WindowMaximized);
    }

    [Fact]
    public void ResetAllRestoresNewLayoutDefaults()
    {
        var settings = new AppSettings
        {
            TargetPath = @"C:\Target",
            GamePath = @"C:\Game",
            LauncherPath = @"C:\Launcher\vodka.exe",
            AppliedProfile = "Default",
            FirstRunCompleted = true,
            WindowWidth = 1600,
            WindowHeight = 1000,
            WindowX = 10,
            WindowY = 20,
            WindowMaximized = true,
            LibraryListWidth = 700,
            LibraryTab = "Files",
            LibrarySearch = "x",
            LibraryKindFilter = "Script",
            LibraryStatusFilter = "Enabled",
            LibrarySort = "Size",
            SaveFolder = @"C:\Saves",
        };

        settings.ResetAll();

        Assert.Equal("", settings.TargetPath);
        Assert.Equal("", settings.GamePath);
        Assert.Equal("", settings.LauncherPath);
        Assert.Equal("", settings.AppliedProfile);
        Assert.False(settings.FirstRunCompleted);
        Assert.Equal(AppSettings.DefaultWindowWidth, settings.WindowWidth);
        Assert.Equal(AppSettings.DefaultWindowHeight, settings.WindowHeight);
        Assert.True(double.IsNaN(settings.WindowX));
        Assert.True(double.IsNaN(settings.WindowY));
        Assert.False(settings.WindowMaximized);
        Assert.Equal(AppSettings.DefaultLibraryListWidth, settings.LibraryListWidth);
        Assert.Equal("Library", settings.LibraryTab);
        Assert.Equal("", settings.LibrarySearch);
        Assert.Equal("All", settings.LibraryKindFilter);
        Assert.Equal("All", settings.LibraryStatusFilter);
        Assert.Equal("Load order", settings.LibrarySort);
        Assert.Equal("", settings.SaveFolder);
    }
}

public sealed class ThemeScaleTests
{
    [Theory]
    [InlineData(10, 10d / 13d)]
    [InlineData(13, 1d)]
    [InlineData(16, 16d / 13d)]
    public void ScaleForIsClampedLinearMultiplier(double fontSize, double expected)
    {
        Assert.Equal(expected, ThemeManager.ScaleFor(fontSize), 10);
    }

    [Fact]
    public void ScaleForClampsOutOfRangeSizes()
    {
        Assert.Equal(ThemeManager.MinFontSize, ThemeManager.ScaleFor(2) * ThemeManager.ScaleReference);
        Assert.Equal(ThemeManager.MaxFontSize, ThemeManager.ScaleFor(400) * ThemeManager.ScaleReference);
    }

    [Fact]
    public void ScaleFontRoundsToHalfPointsAndReferenceSizeIsUnchanged()
    {
        Assert.Equal(13, ThemeManager.ScaleFont(13, 13));
        Assert.Equal(22, ThemeManager.ScaleFont(22, 13));
        Assert.Equal(17, ThemeManager.ScaleFont(22, 10));
        Assert.Equal(27, ThemeManager.ScaleFont(22, 16));
        Assert.Equal(8, ThemeManager.ScaleFont(8, 13));
    }

    [Fact]
    public void ScaleFontIsMonotonicInFontSize()
    {
        double previous = 0;
        for (double size = ThemeManager.MinFontSize; size <= ThemeManager.MaxFontSize; size += 0.5)
        {
            double scaled = ThemeManager.ScaleFont(12, size);
            Assert.True(scaled >= previous, $"{scaled} < {previous} at {size}");
            previous = scaled;
        }
    }

    [Fact]
    public void EffectiveBodySizeUsesTheRemappedBodySize()
    {
        Assert.True(ThemeManager.EffectiveBodySize(13) > 13);
        Assert.True(ThemeManager.EffectiveBodySize(16) > ThemeManager.EffectiveBodySize(13));
    }

    [Fact]
    public void RemapBasisIsMonotonicAndLiftsSmallText()
    {
        Assert.True(ThemeManager.RemapBasis(10.5) > 10.5);
        Assert.True(ThemeManager.RemapBasis(29) > 29);
        double previous = 0;
        for (double basis = 8; basis <= 36; basis += 0.5)
        {
            double size = ThemeManager.RemapBasis(basis);
            Assert.True(size >= previous, $"{size} < {previous} at {basis}");
            previous = size;
        }
    }

    [Fact]
    public void TokenKeysAreUniqueAndCultureInvariant()
    {
        var keys = new System.Collections.Generic.HashSet<string>(StringComparer.Ordinal);
        for (double basis = 8; basis <= 36; basis += 0.5)
        {
            string fontSizeKey = ThemeManager.FontSizeKey(basis);
            string lineHeightKey = ThemeManager.LineHeightKey(basis);
            Assert.True(keys.Add(fontSizeKey), "duplicate " + fontSizeKey);
            Assert.True(keys.Add(lineHeightKey), "duplicate " + lineHeightKey);
        }

        Assert.Equal(ThemeManager.FontSizeKey(10.5), ThemeManager.FontSizeKey(10.5));
        Assert.DoesNotContain(",", ThemeManager.FontSizeKey(10.5));
    }

    [Fact]
    public void PageIndicesMatchSidebarShortcutOrder()
    {
        Assert.Equal(0, ViModManager.Views.Pages.Home);
        Assert.Equal(1, ViModManager.Views.Pages.Library);
        Assert.Equal(2, ViModManager.Views.Pages.LoadOrder);
        Assert.Equal(3, ViModManager.Views.Pages.Profiles);
        Assert.Equal(4, ViModManager.Views.Pages.Game);
        Assert.Equal(5, ViModManager.Views.Pages.Target);
        Assert.Equal(6, ViModManager.Views.Pages.Activity);
        Assert.Equal(7, ViModManager.Views.Pages.Settings);
        Assert.Equal(8, ViModManager.Views.Pages.Count);
    }
}
