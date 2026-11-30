using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace ViModManager.Core;

/// <summary>One user-supplied script file found in the chosen target folder.</summary>
public sealed record ScriptFileEntry(string RelativePath, string Name, long Bytes, bool Enabled);

/// <summary>Read-only inventory of script files plus bounded rename actions.</summary>
public sealed record ScriptScanResult(
    string Path,
    IReadOnlyList<ScriptFileEntry> Files,
    string Message);

/// <summary>
/// File-only management for user-supplied <c>.asi</c> scripts. Renaming a file is the whole feature:
/// this type never installs a loader, injects code, changes a process, or claims online compatibility.
/// </summary>
public static class ScriptFiles
{
    public const string DisabledSuffix = ".disabled";
    private const int MaxFiles = 20_000;

    public static ScriptScanResult Scan(string? folder)
    {
        string? root = TryRoot(folder);
        if (root is null)
        {
            return new ScriptScanResult("", Array.Empty<ScriptFileEntry>(),
                "Choose an existing target folder first.");
        }

        var files = new List<ScriptFileEntry>();
        bool truncated = false;
        try
        {
            Walk(root, root, files, () => truncated = true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return new ScriptScanResult(root, files,
                files.Count == 0
                    ? "That folder could not be fully read."
                    : $"Found {files.Count} script file(s); part of the folder was unreadable.");
        }

        files = files.OrderBy(file => file.RelativePath, StringComparer.OrdinalIgnoreCase).ToList();
        int enabled = files.Count(file => file.Enabled);
        int disabled = files.Count - enabled;
        string message = files.Count == 0
            ? "No .asi script files found in this folder."
            : $"{enabled} enabled · {disabled} disabled"
              + (truncated ? " · scan stopped after 20,000 files" : "");
        return new ScriptScanResult(root, files, message);
    }

    /// <summary>
    /// Returns the stable <c>.asi</c> identity for either managed file name. Saved sets use this
    /// base path so a later rename does not orphan the recorded state.
    /// </summary>
    public static string BasePath(string relativePath)
    {
        string safe = Paths.SafeRelative(relativePath);
        return IsDisabledAsi(safe)
            ? safe.Substring(0, safe.Length - DisabledSuffix.Length)
            : safe;
    }

    /// <summary>True when a relative path is one of the two file names this component manages.</summary>
    public static bool IsManaged(string? relativePath)
    {
        string safe;
        try
        {
            safe = Paths.SafeRelative(relativePath);
        }
        catch (PackageException)
        {
            return false;
        }

        return IsEnabledAsi(safe) || IsDisabledAsi(safe);
    }

    /// <summary>Renames one user-supplied script between <c>.asi</c> and <c>.asi.disabled</c>.</summary>
    public static void SetEnabled(string? folder, string relativePath, bool enabled)
    {
        string? root = TryRoot(folder);
        if (root is null)
        {
            throw new PackageException("Choose an existing target folder first.");
        }

        string safe;
        try
        {
            safe = Paths.SafeRelative(relativePath);
        }
        catch (PackageException)
        {
            throw new PackageException("That script path is not safe to rename.");
        }

        bool isEnabled = IsEnabledAsi(safe);
        bool isDisabled = IsDisabledAsi(safe);
        if (!isEnabled && !isDisabled)
        {
            throw new PackageException("Only .asi script files can be toggled here.");
        }

        if (isEnabled == enabled)
        {
            return;
        }

        string targetRelative = enabled
            ? safe.Substring(0, safe.Length - DisabledSuffix.Length)
            : safe + DisabledSuffix;
        string current = Paths.ResolveWithin(root, safe);
        string target = Paths.ResolveWithin(root, targetRelative);
        if (!File.Exists(current))
        {
            throw new PackageException("That script file is no longer in the target folder.");
        }

        if (File.Exists(target) || Directory.Exists(target))
        {
            throw new PackageException($"A file already exists at {targetRelative}. Remove it before renaming this script.");
        }

        File.Move(current, target);
    }

    private static string? TryRoot(string? folder)
    {
        if (string.IsNullOrWhiteSpace(folder))
        {
            return null;
        }

        try
        {
            string root = Path.GetFullPath(folder);
            return Directory.Exists(root) ? root : null;
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException
            or PathTooLongException)
        {
            return null;
        }
    }

    private static void Walk(
        string root,
        string directory,
        List<ScriptFileEntry> files,
        Action onLimit)
    {
        if (files.Count >= MaxFiles)
        {
            onLimit();
            return;
        }

        foreach (string file in Directory.EnumerateFiles(directory, "*", SearchOption.TopDirectoryOnly))
        {
            if (files.Count >= MaxFiles)
            {
                onLimit();
                return;
            }

            string? relative = TryRelative(root, file);
            if (relative is null)
            {
                continue;
            }

            bool enabled = IsEnabledAsi(relative);
            if (!enabled && !IsDisabledAsi(relative))
            {
                continue;
            }

            try
            {
                long bytes = new FileInfo(file).Length;
                files.Add(new ScriptFileEntry(relative, Path.GetFileName(relative), bytes, enabled));
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // A locked script still appears without a size when the metadata is unavailable.
                files.Add(new ScriptFileEntry(relative, Path.GetFileName(relative), 0, enabled));
            }
        }

        foreach (string child in Directory.EnumerateDirectories(directory, "*", SearchOption.TopDirectoryOnly))
        {
            if (Paths.IsReparsePoint(child))
            {
                continue;
            }

            Walk(root, child, files, onLimit);
        }
    }

    private static string? TryRelative(string root, string file)
    {
        try
        {
            string relative = Path.GetRelativePath(root, file).Replace('\\', '/');
            string safe = Paths.SafeRelative(relative);
            string resolved = Paths.ResolveWithin(root, safe);
            return string.Equals(resolved, Path.GetFullPath(file), StringComparison.OrdinalIgnoreCase)
                ? safe
                : null;
        }
        catch (Exception exception) when (exception is PackageException or ArgumentException
            or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    private static bool IsEnabledAsi(string path) =>
        path.EndsWith(".asi", StringComparison.OrdinalIgnoreCase);

    private static bool IsDisabledAsi(string path)
    {
        if (!path.EndsWith(DisabledSuffix, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        string stem = path.Substring(0, path.Length - DisabledSuffix.Length);
        return IsEnabledAsi(stem);
    }
}
