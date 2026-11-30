using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace ViModManager.Core;

/// <summary>A saved enabled/disabled state for user-supplied script files.</summary>
public sealed class ScriptSet
{
    public string Name { get; set; } = "";
    public string UpdatedAt { get; set; } = "";
    public string TargetPath { get; set; } = "";
    public List<ScriptSetEntry> Files { get; set; } = new();

    public override string ToString() => Name;
}

public sealed class ScriptSetEntry
{
    public string Path { get; set; } = "";
    public bool Enabled { get; set; }
}

public sealed class ScriptSetDatabase
{
    public List<ScriptSet> Sets { get; set; } = new();
}

/// <summary>Outcome of applying a saved script set to the currently selected target folder.</summary>
public sealed record ScriptSetResult(
    int Applied,
    int Skipped,
    IReadOnlyList<string> Errors,
    string Message);

/// <summary>
/// Saves and reapplies file states for user-supplied <c>.asi</c> scripts. Applying a set only
/// renames files between <c>.asi</c> and <c>.asi.disabled</c>; it never creates a file, installs a
/// loader, changes a process, or checks online-mode rules. Missing or blocked files are skipped.
/// </summary>
public static class ScriptSets
{
    public const int MaxSets = 64;
    public const int MaxName = 80;
    public const int MaxEntries = 20_000;

    public static IReadOnlyList<ScriptSet> List(JsonStore<ScriptSetDatabase> store) =>
        store.Current.Sets
            .OrderBy(set => set.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

    /// <summary>Captures the current names only; no script bytes are copied or hashed.</summary>
    public static ScriptSet Capture(JsonStore<ScriptSetDatabase> store, string? name, string? folder)
    {
        string label = CleanName(name);
        if (store.Current.Sets.Count >= MaxSets)
        {
            throw new PackageException($"At most {MaxSets} script sets can be saved on this machine.");
        }

        if (store.Current.Sets.Any(set => string.Equals(set.Name, label, StringComparison.OrdinalIgnoreCase)))
        {
            throw new PackageException($"A script set named “{label}” already exists.");
        }

        ScriptScanResult scan = ScriptFiles.Scan(folder);
        if (scan.Path.Length == 0)
        {
            throw new PackageException("Choose an existing target folder first.");
        }

        if (scan.Files.Count > MaxEntries)
        {
            throw new PackageException($"A script set can record at most {MaxEntries} file(s).");
        }

        var set = new ScriptSet
        {
            Name = label,
            UpdatedAt = DateTimeOffset.UtcNow.ToString("O"),
            TargetPath = scan.Path,
            Files = scan.Files.Select(file => new ScriptSetEntry
            {
                Path = ScriptFiles.BasePath(file.RelativePath),
                Enabled = file.Enabled,
            }).ToList(),
        };

        store.Current.Sets.Add(set);
        store.Save();
        return set;
    }

    /// <summary>Renames only recorded files that still exist; unrecorded scripts are left alone.</summary>
    public static ScriptSetResult Apply(ScriptSet set, string? folder)
    {
        if (set is null)
        {
            throw new PackageException("Choose a saved script set first.");
        }

        ScriptScanResult scan = ScriptFiles.Scan(folder);
        if (scan.Path.Length == 0)
        {
            throw new PackageException("Choose an existing target folder first.");
        }

        var current = new Dictionary<string, ScriptFileEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (ScriptFileEntry file in scan.Files)
        {
            current.TryAdd(ScriptFiles.BasePath(file.RelativePath), file);
        }

        var wanted = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        var errors = new List<string>();
        int applied = 0;
        int skipped = 0;
        foreach (ScriptSetEntry entry in set.Files ?? new List<ScriptSetEntry>())
        {
            if (!ScriptFiles.IsManaged(entry.Path))
            {
                skipped++;
                errors.Add($"{entry.Path}: not a managed .asi path; skipped");
                continue;
            }

            string identity = ScriptFiles.BasePath(entry.Path);
            if (!wanted.TryAdd(identity, entry.Enabled))
            {
                skipped++;
                errors.Add($"{identity}: duplicate entry; skipped");
            }
        }

        foreach (var pair in wanted)
        {
            if (!current.TryGetValue(pair.Key, out ScriptFileEntry? file))
            {
                skipped++;
                errors.Add($"{pair.Key}: file no longer exists; skipped");
                continue;
            }

            if (file.Enabled == pair.Value)
            {
                continue;
            }

            try
            {
                ScriptFiles.SetEnabled(scan.Path, file.RelativePath, pair.Value);
                applied++;
            }
            catch (Exception exception) when (exception is PackageException or IOException
                or UnauthorizedAccessException)
            {
                skipped++;
                errors.Add($"{file.RelativePath}: {exception.Message}");
            }
        }

        string message = applied == 0 && skipped == 0
            ? "The target folder already matches this script set."
            : $"Renamed {applied} file(s); skipped {skipped}.";
        return new ScriptSetResult(applied, skipped, errors, message);
    }

    public static void Delete(JsonStore<ScriptSetDatabase> store, ScriptSet set)
    {
        if (set is null)
        {
            throw new PackageException("Choose a saved script set first.");
        }

        store.Current.Sets.RemoveAll(saved =>
            string.Equals(saved.Name, set.Name, StringComparison.OrdinalIgnoreCase));
        store.Save();
    }

    private static string CleanName(string? value)
    {
        string raw = (value ?? "").Trim();
        if (raw.Length == 0 || raw.Length > MaxName || raw.Any(char.IsControl))
        {
            throw new PackageException($"A script set name must be 1 to {MaxName} characters with no line breaks.");
        }

        return raw;
    }
}
