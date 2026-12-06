using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using ViModManager.Models;

namespace ViModManager.Core;

/// <summary>One mod in a shareable setup. Only metadata and HTTPS links are stored.</summary>
public sealed class ModpackEntry
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Version { get; set; } = "";
    public string Author { get; set; } = "";
    public string Package { get; set; } = "";
    public string Sha256 { get; set; } = "";
    public bool Enabled { get; set; }
    public int Priority { get; set; }
    public string Kind { get; set; } = "";
    public int FileCount { get; set; }

    /// <summary>Pinned package length in bytes when known (0 = not pinned).</summary>
    public long Size { get; set; }

    public string SourceUrl { get; set; } = "";
    public string SourceETag { get; set; } = "";
    public string SourceLastModified { get; set; } = "";
    public long? SourceLength { get; set; }
    public Dictionary<string, string> Config { get; set; } = new();

    /// <summary>Chosen optional file group ids. The flag distinguishes "none" from "defaults".</summary>
    public List<string> SelectedGroups { get; set; } = new();
    public bool UseDefaultGroups { get; set; } = true;
}

/// <summary>A shared per-file winner, referenced by package name so local ids do not matter.</summary>
public sealed class ModpackFileOverride
{
    public string Destination { get; set; } = "";
    public string Winner { get; set; } = "";
}

/// <summary>
/// A tiny, asset-free description of a load order. It is JSON with a .vmmpack extension: no
/// package bytes, archives, scripts, keys or game files can be carried inside it.
/// </summary>
public sealed class ModpackDocument
{
    public int Version { get; set; } = 1;
    public string Name { get; set; } = "";
    public string ProfileName { get; set; } = "";
    public string CreatedAt { get; set; } = "";
    public bool ContainsPackageFiles { get; set; }
    public List<ModpackEntry> Entries { get; set; } = new();
    public List<ModpackFileOverride> FileOverrides { get; set; } = new();
    public List<string> Warnings { get; set; } = new();
}

public sealed record ModpackApplyResult(
    int Applied,
    IReadOnlyList<ModpackEntry> Missing,
    IReadOnlyList<string> Warnings);

/// <summary>Builds, reads and matches asset-free modpack lists.</summary>
public static class ModpackBundles
{
    public const string Extension = ".vmmpack";
    public const int CurrentVersion = 2;
    public const int OldestReadableVersion = 1;

    private const int MaxFileBytes = 2 * 1024 * 1024;
    private const int MaxEntries = 500;
    private const int MaxText = 120;
    private const int MaxConfigEntries = 100;
    private const int MaxConfigValue = 2000;

    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
    };

    public static ModpackDocument Build(
        string name,
        IReadOnlyList<ModRecord> mods,
        ModProfile? profile,
        IReadOnlyList<FileOverride>? fileOverrides = null)
    {
        var document = new ModpackDocument
        {
            Version = CurrentVersion,
            Name = CleanText(name, MaxText),
            ProfileName = CleanText(profile?.Name, MaxText),
            CreatedAt = DateTimeOffset.UtcNow.ToString("O"),
        };
        if (document.Name.Length == 0)
        {
            document.Name = "Shared setup";
        }

        foreach (ModRecord mod in mods.OrderBy(item => item.Priority)
            .ThenBy(item => item.Name, StringComparer.OrdinalIgnoreCase))
        {
            bool enabled = profile is not null && profile.Enabled.TryGetValue(mod.Id, out bool saved)
                ? saved
                : mod.Enabled;
            var config = profile is not null && profile.Config.TryGetValue(mod.Id, out var fromProfile)
                ? fromProfile
                : mod.Config;

            document.Entries.Add(new ModpackEntry
            {
                Id = SafeToken(mod.Id),
                Name = CleanText(mod.Name, MaxText),
                Version = CleanText(mod.Version, MaxText),
                Author = CleanText(mod.Author, MaxText),
                Package = SafeToken(mod.Package),
                Sha256 = SafeToken(mod.Sha256),
                Enabled = enabled,
                Priority = mod.Priority,
                Kind = CleanText(mod.Kind, 40),
                FileCount = mod.FileCount,
                Size = mod.SourceLength is long packageLength && packageLength >= 0 ? packageLength : 0,
                SourceUrl = SafeUrl(mod.SourceUrl),
                SourceETag = CleanText(mod.SourceETag, 256),
                SourceLastModified = CleanText(mod.SourceLastModified, 256),
                SourceLength = mod.SourceLength is long length && length >= 0 ? length : null,
                Config = CleanConfig(config),
                UseDefaultGroups = mod.UseDefaultFileGroups,
                SelectedGroups = mod.SelectedFileGroups.Select(group => SafeToken(group))
                    .Where(group => group.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase)
                    .OrderBy(group => group, StringComparer.OrdinalIgnoreCase).ToList(),
            });
        }

        foreach (FileOverride fileOverride in fileOverrides ?? Array.Empty<FileOverride>())
        {
            string destination = SafeToken(fileOverride.Destination);
            ModRecord? winner = mods.FirstOrDefault(mod => mod.Id == fileOverride.WinnerId);
            if (destination.Length == 0 || winner is null)
            {
                continue;
            }

            document.FileOverrides.Add(new ModpackFileOverride
            {
                Destination = destination,
                Winner = CleanText(winner.Name, MaxText),
            });
        }

        if (document.Entries.Count == 0)
        {
            document.Warnings.Add("This setup has no packages in the library yet.");
        }
        else if (document.Entries.All(entry => entry.SourceUrl.Length == 0))
        {
            document.Warnings.Add("No saved download links were included. Recipients must supply their own package files.");
        }

        return document;
    }

    public static string Write(string path, ModpackDocument document)
    {
        if (!string.Equals(Path.GetExtension(path), Extension, StringComparison.OrdinalIgnoreCase))
        {
            throw new PackageException($"A modpack must end in {Extension}.");
        }

        if (document.Version != CurrentVersion)
        {
            document.Version = CurrentVersion;
        }

        string full = Path.GetFullPath(path);
        string? directory = Path.GetDirectoryName(full);
        if (directory is null)
        {
            throw new PackageException("The modpack path is incomplete.");
        }

        Directory.CreateDirectory(directory);
        string temporary = Path.Combine(
            directory, $".{Path.GetFileName(full)}-{Guid.NewGuid():N}.tmp");
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var writer = new StreamWriter(stream))
            {
                writer.Write(JsonSerializer.Serialize(document, Options));
            }

            File.Move(temporary, full, true);
        }
        finally
        {
            TryDelete(temporary);
        }

        return full;
    }

    public static ModpackDocument Read(string path)
    {
        if (!string.Equals(Path.GetExtension(path), Extension, StringComparison.OrdinalIgnoreCase))
        {
            throw new PackageException($"Choose a {Extension} file.");
        }

        string full = Path.GetFullPath(path);
        if (!File.Exists(full))
        {
            throw new PackageException("That modpack file does not exist.");
        }

        if (new FileInfo(full).Length > MaxFileBytes)
        {
            throw new PackageException("That modpack is too large to be a metadata-only file.");
        }

        ModpackDocument? document;
        try
        {
            document = JsonSerializer.Deserialize<ModpackDocument>(File.ReadAllText(full), Options);
        }
        catch (JsonException)
        {
            throw new PackageException($"That file is not a readable {Extension} modpack.");
        }

        if (document is null
            || document.Version < OldestReadableVersion
            || document.Version > CurrentVersion)
        {
            throw new PackageException("That file is not a supported modpack version.");
        }

        if (document.ContainsPackageFiles)
        {
            throw new PackageException(
                "This file claims to contain packaged assets. VI Mod Manager only accepts metadata-only modpacks.");
        }

        document.Name = CleanText(document.Name, MaxText);
        document.ProfileName = CleanText(document.ProfileName, MaxText);
        document.Warnings = document.Warnings ?? new List<string>();
        document.FileOverrides = document.FileOverrides ?? new List<ModpackFileOverride>();
        var warnings = document.Warnings.Select(item => CleanText(item, 300)).Where(item => item.Length > 0).ToList();

        var entries = new List<ModpackEntry>();
        foreach (ModpackEntry? entry in (document.Entries ?? new List<ModpackEntry>()).Take(MaxEntries))
        {
            if (entry is null)
            {
                continue;
            }

            string url = SafeUrl(entry.SourceUrl);
            if (entry.SourceUrl.Length > 0 && url.Length == 0)
            {
                warnings.Add($"Skipped an unsafe download link for {CleanText(entry.Name, 60)}.");
            }

            entries.Add(new ModpackEntry
            {
                Id = SafeToken(entry.Id),
                Name = CleanText(entry.Name, MaxText),
                Version = CleanText(entry.Version, MaxText),
                Author = CleanText(entry.Author, MaxText),
                Package = SafeToken(entry.Package),
                Sha256 = SafeToken(entry.Sha256),
                Enabled = entry.Enabled,
                Priority = entry.Priority,
                Kind = CleanText(entry.Kind, 40),
                FileCount = Math.Clamp(entry.FileCount, 0, 1_000_000),
                Size = entry.Size < 0 ? 0 : entry.Size,
                SourceUrl = url,
                SourceETag = CleanText(entry.SourceETag, 256),
                SourceLastModified = CleanText(entry.SourceLastModified, 256),
                SourceLength = entry.SourceLength is long length && length >= 0 ? length : null,
                Config = CleanConfig(entry.Config),
                UseDefaultGroups = entry.UseDefaultGroups,
                SelectedGroups = (entry.SelectedGroups ?? new List<string>())
                    .Select(group => SafeToken(group))
                    .Where(group => group.Length > 0)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .OrderBy(group => group, StringComparer.OrdinalIgnoreCase)
                    .ToList(),
            });
        }

        document.Entries = entries.Where(entry => entry.Name.Length > 0 || entry.Id.Length > 0).ToList();
        document.FileOverrides = document.FileOverrides.Take(MaxEntries)
            .Select(overrideEntry => new ModpackFileOverride
            {
                Destination = SafeToken(overrideEntry.Destination),
                Winner = CleanText(overrideEntry.Winner, MaxText),
            })
            .Where(overrideEntry => overrideEntry.Destination.Length > 0 && overrideEntry.Winner.Length > 0)
            .ToList();
        document.Warnings = warnings;
        return document;
    }

    public static ModRecord? FindMatch(ModpackEntry entry, IEnumerable<ModRecord> mods)
    {
        var candidates = mods.ToList();
        if (entry.Id.Length > 0)
        {
            ModRecord? byId = candidates.FirstOrDefault(mod => mod.Id == entry.Id);
            if (byId is not null)
            {
                return byId;
            }
        }

        if (entry.Sha256.Length > 0)
        {
            ModRecord? byHash = candidates.FirstOrDefault(mod =>
                string.Equals(mod.Sha256, entry.Sha256, StringComparison.OrdinalIgnoreCase));
            if (byHash is not null)
            {
                return byHash;
            }
        }

        return entry.Name.Length > 0
            ? candidates.FirstOrDefault(mod => string.Equals(mod.Name, entry.Name, StringComparison.OrdinalIgnoreCase))
            : null;
    }

    private static Dictionary<string, string> CleanConfig(IReadOnlyDictionary<string, string>? source)
    {
        var cleaned = new Dictionary<string, string>(StringComparer.Ordinal);
        if (source is null)
        {
            return cleaned;
        }

        foreach (var pair in source)
        {
            string key = SafeToken(pair.Key);
            if (key.Length == 0 || cleaned.Count >= MaxConfigEntries)
            {
                continue;
            }

            cleaned[key] = CleanText(pair.Value, MaxConfigValue);
        }

        return cleaned;
    }

    private static string SafeUrl(string? value)
    {
        try
        {
            return PackageFetcher.ValidateUrl(value).ToString();
        }
        catch (PackageException)
        {
            return "";
        }
    }

    private static string SafeToken(string? value)
    {
        string text = CleanText(value, 128);
        if (text.Length == 0
            || text.Contains('/') || text.Contains('\\')
            || text.Contains("..", StringComparison.Ordinal)
            || Path.IsPathRooted(text))
        {
            return "";
        }

        return text;
    }

    private static string CleanText(string? value, int max) =>
        value is null
            ? ""
            : new string(value.Where(character => !char.IsControl(character)).Take(max).ToArray()).Trim();

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Never mask the export result with a staging cleanup failure.
        }
    }
}
