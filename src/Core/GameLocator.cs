using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace ViModManager.Core;

/// <summary>
/// A read-only observation that a known executable was found in a well-known launcher folder.
/// Hints describe folder and file names only; they are not support or compatibility claims.
/// </summary>
public sealed record GameInstallHint(string Name, string Edition, string Path, string Source);

/// <summary>
/// Looks for a small, fixed set of executable file names inside bounded, well-known launcher
/// directories. Only plain-text launcher metadata is read. The locator never writes to disk,
/// edits the registry, starts processes, opens network connections, or inspects proprietary
/// containers. It is an independent utility and is not affiliated with any publisher or platform.
/// </summary>
public static class GameLocator
{
    private static readonly (string File, string Name)[] KnownExecutables =
    {
        ("GTA5.exe", "Grand Theft Auto V"),
        ("PlayGTAV.exe", "Grand Theft Auto V"),
        ("GTA6.exe", "Grand Theft Auto VI"),
        ("PlayGTA6.exe", "Grand Theft Auto VI"),
        // Current local Xbox workflow: an external runner launches this executable from the
        // selected folder. This is a name observation, not an official PC SKU or support claim.
        ("game_scarlett_master.exe", "GTA VI — Xbox build via external runner"),
    };

    private static readonly Regex QuotedValue = new(
        "\"((?:\\\\|[^\"\\\\])*)\"",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex InstallLocation = new(
        "\"InstallLocation\"\\s*:\\s*\"((?:\\\\|[^\"\\\\])*)\"",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    /// <summary>
    /// Returns neutral install hints, deduplicated by full path (case-insensitive).
    /// Every IO failure is skipped; this method never throws.
    /// </summary>
    public static IReadOnlyList<GameInstallHint> FindInstalls()
    {
        try
        {
            var found = new Dictionary<string, GameInstallHint>(StringComparer.OrdinalIgnoreCase);

            foreach (string common in SteamCommonFolders())
            {
                Scan(common, "Steam library", 1, found);
            }

            foreach (string install in EpicInstallFolders())
            {
                Scan(install, "Epic manifest", 1, found);
            }

            foreach (string root in RockstarFolders())
            {
                Scan(root, "Rockstar launcher default", 2, found);
            }

            return found.Values
                .OrderBy(hint => hint.Path, StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }
        catch (Exception)
        {
            // Discovery is informational; a broken environment must never break the caller.
            return Array.Empty<GameInstallHint>();
        }
    }

    /// <summary>
    /// Inspects only a folder the user explicitly selected. It never scans outside that folder.
    /// </summary>
    public static IReadOnlyList<GameInstallHint> InspectFolder(string? folder)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
            {
                return Array.Empty<GameInstallHint>();
            }

            var found = new Dictionary<string, GameInstallHint>(StringComparer.OrdinalIgnoreCase);
            Inspect(Path.GetFullPath(folder), "Selected folder", found);
            return found.Values
                .OrderBy(hint => hint.Path, StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }
        catch (Exception)
        {
            return Array.Empty<GameInstallHint>();
        }
    }

    private static List<string> SteamCommonFolders()
    {
        var folders = new List<string>();

        string[] vdfPaths =
        {
            Combine(Variable("ProgramFiles(x86)"), "Steam", "steamapps", "libraryfolders.vdf"),
            Combine(Variable("LOCALAPPDATA"), "Steam", "steamapps", "libraryfolders.vdf"),
            Combine(Variable("LOCALAPPDATA"), "Steam", "libraryfolders.vdf"),
        };

        foreach (string vdf in vdfPaths)
        {
            foreach (Match match in QuotedValue.Matches(ReadText(vdf)))
            {
                AddFolder(folders, Combine(Unescape(match.Groups[1].Value), "steamapps", "common"));
            }
        }

        AddFolder(folders, Combine(Variable("ProgramFiles(x86)"), "Steam", "steamapps", "common"));
        AddFolder(folders, Combine(Variable("LOCALAPPDATA"), "Steam", "steamapps", "common"));
        return folders;
    }

    private static List<string> EpicInstallFolders()
    {
        var folders = new List<string>();

        string[] manifestFolders =
        {
            Combine(Variable("PROGRAMDATA"), "Epic", "EpicGamesLauncher", "Data", "Manifests"),
            Combine(Variable("LOCALAPPDATA"), "Epic", "EpicGamesLauncher", "Data", "Manifests"),
        };

        foreach (string directory in manifestFolders)
        {
            foreach (string manifest in FilesIn(directory, "*.item"))
            {
                foreach (Match match in InstallLocation.Matches(ReadText(manifest)))
                {
                    AddFolder(folders, Unescape(match.Groups[1].Value));
                }
            }
        }

        return folders;
    }

    private static List<string> RockstarFolders()
    {
        var folders = new List<string>();
        AddFolder(folders, Combine(Variable("LOCALAPPDATA"), "Rockstar Games", "Launcher"));
        AddFolder(folders, Combine(Variable("ProgramFiles"), "Rockstar Games"));
        return folders;
    }

    private static void Scan(string root, string source, int depth, Dictionary<string, GameInstallHint> found)
    {
        if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
        {
            return;
        }

        var pending = new Queue<(string Folder, int Level)>();
        pending.Enqueue((root, 0));

        // Keep enumeration bounded even if a launcher folder is unusually large.
        int visited = 0;
        while (pending.Count > 0 && visited < 256)
        {
            (string folder, int level) = pending.Dequeue();
            visited++;
            Inspect(folder, source, found);
            if (level >= depth)
            {
                continue;
            }

            foreach (string child in DirectoriesIn(folder))
            {
                pending.Enqueue((child, level + 1));
            }
        }
    }

    private static void Inspect(string folder, string source, Dictionary<string, GameInstallHint> found)
    {
        foreach ((string executable, string displayName) in KnownExecutables)
        {
            string path = Combine(folder, executable);
            if (path.Length == 0 || !File.Exists(path) || found.ContainsKey(path))
            {
                continue;
            }

            found[path] = new GameInstallHint(displayName, EditionFor(path, executable), path, source);
        }
    }

    /// <summary>Label only; a name match says nothing about whether the app supports the game.</summary>
    private static string EditionFor(string path, string executable)
    {
        string name = path.ToLowerInvariant();
        if (string.Equals(executable, "game_scarlett_master.exe", StringComparison.OrdinalIgnoreCase))
        {
            return "Xbox build via external runner";
        }

        if (name.Contains("enhanced", StringComparison.Ordinal))
        {
            return "Enhanced";
        }

        if (name.Contains("series", StringComparison.Ordinal))
        {
            return "Series";
        }

        if (name.Contains("legacy", StringComparison.Ordinal))
        {
            return "Legacy";
        }

        return "Unspecified";
    }

    private static string Combine(params string?[] parts)
    {
        var segments = new List<string>();
        foreach (string? part in parts)
        {
            if (string.IsNullOrWhiteSpace(part))
            {
                return string.Empty;
            }

            segments.Add(part);
        }

        try
        {
            return Path.GetFullPath(Path.Combine(segments.ToArray()));
        }
        catch (Exception)
        {
            return string.Empty;
        }
    }

    private static string? Variable(string name)
    {
        try
        {
            return Environment.GetEnvironmentVariable(name);
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static string ReadText(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return string.Empty;
        }

        try
        {
            return File.Exists(path) ? File.ReadAllText(path) : string.Empty;
        }
        catch (Exception)
        {
            return string.Empty;
        }
    }

    private static string Unescape(string value) => value
        .Replace("\\\\", "\\", StringComparison.Ordinal)
        .Replace("\\\"", "\"", StringComparison.Ordinal)
        .Replace("\\/", "/", StringComparison.Ordinal);

    private static void AddFolder(List<string> folders, string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path))
        {
            return;
        }

        if (!folders.Contains(path, StringComparer.OrdinalIgnoreCase))
        {
            folders.Add(path);
        }
    }

    private static List<string> DirectoriesIn(string folder)
    {
        var children = new List<string>();
        try
        {
            foreach (string child in Directory.EnumerateDirectories(folder))
            {
                try
                {
                    // Reparse points could lead outside the bounded launcher folder.
                    if ((File.GetAttributes(child) & FileAttributes.ReparsePoint) == 0)
                    {
                        children.Add(child);
                    }
                }
                catch (Exception)
                {
                    // A vanished or protected child is ignored.
                }
            }
        }
        catch (Exception)
        {
            // Best-effort enumeration only.
        }

        return children;
    }

    private static List<string> FilesIn(string folder, string pattern)
    {
        var files = new List<string>();
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
        {
            return files;
        }

        try
        {
            files.AddRange(Directory.EnumerateFiles(folder, pattern));
        }
        catch (Exception)
        {
            // An unreadable manifest directory yields no hints.
        }

        return files;
    }
}
