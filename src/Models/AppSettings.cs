using System;
using System.Collections.Generic;
using System.Linq;

namespace ViModManager.Models;

public sealed class AppSettings
{
    public const int MinDownloadMb = 64;
    public const int MaxDownloadMbLimit = 65536;
    public const double MinWindowWidth = 1040;
    public const double MinWindowHeight = 660;
    public const double DefaultWindowWidth = 1280;
    public const double DefaultWindowHeight = 820;
    public const double MinLibraryListWidth = 320;
    public const double MaxLibraryListWidth = 760;
    public const double DefaultLibraryListWidth = 460;

    // ---- appearance -------------------------------------------------------
    public string Accent { get; set; } = "#ff5ca8";
    public string Accent2 { get; set; } = "#b833ff";
    public string Background { get; set; } = "#120a12";
    public string Surface { get; set; } = "#1b1019";
    public string Panel { get; set; } = "#261725";
    public string Text { get; set; } = "#fff5fa";
    public string Muted { get; set; } = "#c9a9bd";
    public int FontSize { get; set; } = 17;
    public string ThemePreset { get; set; } = "Pink";
    public string CornerStyle { get; set; } = "Rounded";
    public string Density { get; set; } = "Comfortable";
    public bool AccentGradient { get; set; } = true;

    // ---- workspace --------------------------------------------------------
    public string TargetPath { get; set; } = "";

    public void RememberTarget(string path)
    {
        string trimmed = path.Trim();
        if (trimmed.Length == 0)
        {
            return;
        }

        SavedTargets.RemoveAll(saved => string.Equals(saved, trimmed, StringComparison.OrdinalIgnoreCase));
        SavedTargets.Insert(0, trimmed);
        if (SavedTargets.Count > 12)
        {
            SavedTargets.RemoveRange(12, SavedTargets.Count - 12);
        }
    }

    public void ForgetTarget(string path) =>
        SavedTargets.RemoveAll(saved => string.Equals(saved, path.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>Recently used deployment folders, most recent first; paths are local only.</summary>
    public List<string> SavedTargets { get; set; } = new();

    public bool RememberLastPage { get; set; } = true;
    public string StartPage { get; set; } = "Home";
    public int LastPage { get; set; }
    /// <summary>Optional game install folder chosen during first-run setup (local only).</summary>
    public string GamePath { get; set; } = "";

    /// <summary>Optional launcher executable outside the game folder (local path only).</summary>
    public string LauncherPath { get; set; } = "";

    /// <summary>Recently used game folders, most recent first; local paths only.</summary>
    public List<string> SavedGameFolders { get; set; } = new();

    public void RememberGameFolder(string folder)
    {
        string trimmed = (folder ?? "").Trim();
        if (trimmed.Length == 0)
        {
            return;
        }

        SavedGameFolders.RemoveAll(saved => string.Equals(saved, trimmed, StringComparison.OrdinalIgnoreCase));
        SavedGameFolders.Insert(0, trimmed);
        if (SavedGameFolders.Count > 12)
        {
            SavedGameFolders.RemoveRange(12, SavedGameFolders.Count - 12);
        }
    }

    public void ForgetGameFolder(string folder) =>
        SavedGameFolders.RemoveAll(saved =>
            string.Equals(saved, (folder ?? "").Trim(), StringComparison.OrdinalIgnoreCase));
    /// <summary>Name of the profile whose switch/apply last succeeded, if any.</summary>
    public string AppliedProfile { get; set; } = "";
    /// <summary>True once the first-run wizard has been completed or skipped.</summary>
    public bool FirstRunCompleted { get; set; }

    // ---- window and workspace layout (local persistence) -------------------
    public double WindowWidth { get; set; } = DefaultWindowWidth;
    public double WindowHeight { get; set; } = DefaultWindowHeight;
    public double WindowX { get; set; } = double.NaN;
    public double WindowY { get; set; } = double.NaN;
    public bool WindowMaximized { get; set; }
    public double LibraryListWidth { get; set; } = DefaultLibraryListWidth;
    public string LibraryTab { get; set; } = "Library";
    public string LibrarySearch { get; set; } = "";
    public string LibraryKindFilter { get; set; } = "All";
    public string LibraryStatusFilter { get; set; } = "All";
    public string LibrarySort { get; set; } = "Load order";
    /// <summary>Last save folder used by Game → Saves (local path, never uploaded).</summary>
    public string SaveFolder { get; set; } = "";
    /// <summary>Copy the save folder into the target profile's backups before a profile switch.</summary>
    public bool BackupSavesBeforeProfileSwitch { get; set; }

    // ---- behaviour --------------------------------------------------------
    public bool ConfirmDelete { get; set; } = true;
    public bool ConfirmUnload { get; set; } = true;
    public bool AutoVerifyImport { get; set; } = true;
    public bool EnableNewMods { get; set; } = true;

    // ---- imports & downloads ---------------------------------------------
    public string DefaultAuthor { get; set; } = "";
    /// <summary>Use the automatic ceiling (a quarter of free space, capped at 64 GB).</summary>
    public bool AutoDownloadLimit { get; set; } = true;
    /// <summary>Manual ceiling in MiB, used only when AutoDownloadLimit is false.</summary>
    public int MaxDownloadMb { get; set; } = 65536;
    public bool OpenAfterFetch { get; set; } = true;
    public List<string> RecentLinks { get; set; } = new();
    /// <summary>Opt-in per-user Windows registration of vmm://install links.</summary>
    public bool RegisterUriProtocol { get; set; }
    /// <summary>Opt-in read-only checks of source URLs saved with imported packages.</summary>
    public bool EnableUpdateChecks { get; set; }

    /// <summary>Days to keep items in the local recycle bin; 0 keeps them until emptied.</summary>
    public int TrashRetentionDays { get; set; }

    /// <summary>Maximum items in the recycle bin; 0 is unlimited.</summary>
    public int TrashMaxItems { get; set; }
    /// <summary>Permits an explicit pass that hard-links byte-identical packages in the library.</summary>
    public bool UsePackageHardLinks { get; set; }

    /// <summary>
    /// Opt-in: link same-volume deployed payloads from the payload cache instead of copying them.
    /// Falls back to a copy for every failure, including a target on another volume.
    /// </summary>
    public bool UseTargetHardLinks { get; set; }

    /// <summary>
    /// The first-run wizard appears only when setup has never been finished/skipped and no target
    /// folder is saved (fresh settings or an existing workspace without a target).
    /// </summary>
    public bool ShouldShowFirstRun() =>
        !FirstRunCompleted && string.IsNullOrWhiteSpace(TargetPath);

    /// <summary>Clamps values loaded from older or hand-edited settings documents.</summary>
    public void Normalize()
    {
        MaxDownloadMb = System.Math.Clamp(MaxDownloadMb, MinDownloadMb, MaxDownloadMbLimit);
        TrashRetentionDays = System.Math.Clamp(TrashRetentionDays, 0, 3650);
        TrashMaxItems = System.Math.Clamp(TrashMaxItems, 0, 10000);
        RecentLinks ??= new List<string>();
        SavedTargets ??= new List<string>();
        SavedGameFolders ??= new List<string>();
        GamePath = (GamePath ?? "").Trim();
        LauncherPath = (LauncherPath ?? "").Trim();
        AppliedProfile = (AppliedProfile ?? "").Trim();
        LibrarySearch ??= "";
        LibraryTab = string.Equals(LibraryTab, "Files", StringComparison.OrdinalIgnoreCase) ? "Files" : "Library";
        LibraryKindFilter = string.IsNullOrWhiteSpace(LibraryKindFilter) ? "All" : LibraryKindFilter.Trim();
        LibraryStatusFilter = LibraryStatusFilter is "Enabled" or "Disabled" or "Deployed" or "Not deployed"
            ? LibraryStatusFilter
            : "All";
        LibrarySort = LibrarySort is "Name" or "Size" ? LibrarySort : "Load order";
        SaveFolder = (SaveFolder ?? "").Trim();
        LibraryListWidth = double.IsFinite(LibraryListWidth)
            ? System.Math.Clamp(LibraryListWidth, MinLibraryListWidth, MaxLibraryListWidth)
            : DefaultLibraryListWidth;
        WindowWidth = double.IsFinite(WindowWidth)
            ? System.Math.Clamp(WindowWidth, MinWindowWidth, 7680)
            : DefaultWindowWidth;
        WindowHeight = double.IsFinite(WindowHeight)
            ? System.Math.Clamp(WindowHeight, MinWindowHeight, 4320)
            : DefaultWindowHeight;
        if (!double.IsFinite(WindowX))
        {
            WindowX = double.NaN;
        }

        if (!double.IsFinite(WindowY))
        {
            WindowY = double.NaN;
        }

        SavedTargets = SavedTargets
            .Where(path => !string.IsNullOrWhiteSpace(path))
            .Select(path => path.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(12)
            .ToList();
        SavedGameFolders = SavedGameFolders
            .Where(path => !string.IsNullOrWhiteSpace(path))
            .Select(path => path.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(12)
            .ToList();
        if (!OperatingSystem.IsWindows())
        {
            RegisterUriProtocol = false;
            UsePackageHardLinks = false;
            UseTargetHardLinks = false;
        }
    }

    public void ResetColors()
    {
        Accent = "#ff5ca8";
        Accent2 = "#b833ff";
        Background = "#120a12";
        Surface = "#1b1019";
        Panel = "#261725";
        Text = "#fff5fa";
        Muted = "#c9a9bd";
        ThemePreset = "Pink";
        CornerStyle = "Rounded";
        Density = "Comfortable";
        AccentGradient = true;
    }

    public void ResetAll()
    {
        ResetColors();
        FontSize = 17;
        TargetPath = "";
        SavedTargets = new List<string>();
        RememberLastPage = true;
        StartPage = "Home";
        LastPage = 0;
        GamePath = "";
        LauncherPath = "";
        SavedGameFolders = new List<string>();
        AppliedProfile = "";
        FirstRunCompleted = false;
        WindowWidth = DefaultWindowWidth;
        WindowHeight = DefaultWindowHeight;
        WindowX = double.NaN;
        WindowY = double.NaN;
        WindowMaximized = false;
        LibraryListWidth = DefaultLibraryListWidth;
        LibraryTab = "Library";
        LibrarySearch = "";
        LibraryKindFilter = "All";
        LibraryStatusFilter = "All";
        LibrarySort = "Load order";
        SaveFolder = "";
        BackupSavesBeforeProfileSwitch = false;
        ConfirmDelete = true;
        ConfirmUnload = true;
        AutoVerifyImport = true;
        EnableNewMods = true;
        DefaultAuthor = "";
        AutoDownloadLimit = true;
        MaxDownloadMb = 65536;
        OpenAfterFetch = true;
        RecentLinks = new List<string>();
        RegisterUriProtocol = false;
        EnableUpdateChecks = false;
        UsePackageHardLinks = false;
        UseTargetHardLinks = false;
        TrashRetentionDays = 0;
        TrashMaxItems = 0;
    }
}
