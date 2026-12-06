using System;
using System.Collections.Generic;
using System.Linq;

namespace ViModManager.Models;

public sealed class AppSettings
{
    public const int MinDownloadMb = 64;
    public const int MaxDownloadMbLimit = 65536;

    // ---- appearance -------------------------------------------------------
    public string Accent { get; set; } = "#ff5ca8";
    public string Accent2 { get; set; } = "#b833ff";
    public string Background { get; set; } = "#120a12";
    public string Surface { get; set; } = "#1b1019";
    public string Panel { get; set; } = "#261725";
    public string Text { get; set; } = "#fff5fa";
    public string Muted { get; set; } = "#c9a9bd";
    public int FontSize { get; set; } = 13;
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
    public string StartPage { get; set; } = "Overview";
    public int LastPage { get; set; }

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

    /// <summary>Clamps values loaded from older or hand-edited settings documents.</summary>
    public void Normalize()
    {
        MaxDownloadMb = System.Math.Clamp(MaxDownloadMb, MinDownloadMb, MaxDownloadMbLimit);
        TrashRetentionDays = System.Math.Clamp(TrashRetentionDays, 0, 3650);
        TrashMaxItems = System.Math.Clamp(TrashMaxItems, 0, 10000);
        RecentLinks ??= new List<string>();
        SavedTargets ??= new List<string>();
        SavedTargets = SavedTargets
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
        FontSize = 13;
        TargetPath = "";
        SavedTargets = new List<string>();
        RememberLastPage = true;
        StartPage = "Overview";
        LastPage = 0;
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
