using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using ViModManager.Models;

namespace ViModManager.Core;

/// <summary>One collection entry and the local zip that satisfies it, when one exists.</summary>
public sealed record CollectionMatch(ModpackEntry Entry, string Path, string Status);

/// <summary>
/// Read-only result of matching a metadata-only collection against a folder of package zips.
/// Status is <c>present</c>, <c>mismatch</c> (same name, different hash) or <c>missing</c>.
/// </summary>
public sealed record CollectionResolution(
    IReadOnlyList<CollectionMatch> Matches,
    IReadOnlyList<string> ExtraFiles,
    IReadOnlyList<string> Warnings)
{
    public int PresentCount => Matches.Count(match => match.Status == "present");
    public int MismatchCount => Matches.Count(match => match.Status == "mismatch");
    public int MissingCount => Matches.Count(match => match.Status == "missing");
}

/// <summary>Outcome of importing the present packages and applying the collection metadata.</summary>
public sealed record CollectionInstallResult(
    int Imported,
    int Applied,
    IReadOnlyList<string> Missing,
    IReadOnlyList<string> Warnings);

/// <summary>
/// Resolves a `.vmmpack` from files the user already has. It hosts nothing, downloads nothing and
/// treats every zip as opaque. Only a SHA-256 match is called verified; a name-only match is
/// reported as a mismatch when the collection pinned a different hash.
/// </summary>
public static class CollectionResolver
{
    private const int MaxFiles = 5000;

    public static CollectionResolution Resolve(ModpackDocument document, string folder)
    {
        string root = Path.GetFullPath(folder);
        if (!Directory.Exists(root))
        {
            throw new PackageException("That collection folder does not exist.");
        }

        var warnings = new List<string>();
        var hashes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var byName = new Dictionary<string, (string Path, string Hash)>(StringComparer.OrdinalIgnoreCase);
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var candidates = Directory.EnumerateFiles(root, "*.zip", SearchOption.AllDirectories)
            .Take(MaxFiles + 1)
            .ToList();
        if (candidates.Count > MaxFiles)
        {
            candidates.RemoveAt(candidates.Count - 1);
            warnings.Add($"Only the first {MaxFiles:N0} zip files were scanned.");
        }

        candidates.Sort(StringComparer.OrdinalIgnoreCase);

        foreach (string file in candidates)
        {
            try
            {
                string hash = Hashing.Sha256File(file);
                hashes.TryAdd(hash, file);
                byName.TryAdd(Path.GetFileName(file), (file, hash));
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                warnings.Add("Skipped unreadable file: " + Path.GetFileName(file));
            }
        }

        if (hashes.Count == 0)
        {
            warnings.Add("No package zips were found in that folder.");
        }

        var matches = new List<CollectionMatch>();
        foreach (ModpackEntry entry in document.Entries)
        {
            string? path = null;
            string status = "missing";

            if (entry.Sha256.Length == 64 && hashes.TryGetValue(entry.Sha256, out string? byHash))
            {
                path = byHash;
                status = "present";
            }
            else if (entry.Package.Length > 0
                     && byName.TryGetValue(entry.Package, out (string Path, string Hash) byFile))
            {
                path = byFile.Path;
                long length = new FileInfo(byFile.Path).Length;
                bool wrongSize = entry.Size > 0 && length != entry.Size;
                bool wrongHash = entry.Sha256.Length == 64
                    && !string.Equals(entry.Sha256, byFile.Hash, StringComparison.OrdinalIgnoreCase);
                if (wrongSize || wrongHash)
                {
                    status = "mismatch";
                }
                else
                {
                    status = "present";
                    if (entry.Sha256.Length == 0)
                    {
                        warnings.Add(entry.Size > 0
                            ? entry.Name + " matched by file name and size only (no pinned hash)."
                            : entry.Name + " matched by file name only (no pinned hash or size).");
                    }
                }
            }

            if (path is not null)
            {
                used.Add(path);
            }

            matches.Add(new CollectionMatch(entry, path ?? "", status));
        }

        var extra = hashes.Values
            .Where(path => !used.Contains(path))
            .Select(path => Path.GetFileName(path))
            .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        return new CollectionResolution(matches, extra, warnings);
    }

    /// <summary>Imports every present package, then applies the collection's metadata.</summary>
    public static CollectionInstallResult Install(ModManager manager, ModpackDocument document, string folder)
    {
        CollectionResolution resolution = Resolve(document, folder);
        var warnings = new List<string>(resolution.Warnings);
        var presentHashes = manager.ListMods()
            .Select(mod => mod.Sha256)
            .Where(hash => hash.Length > 0)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        int imported = 0;

        foreach (CollectionMatch match in resolution.Matches.Where(item => item.Status == "present"))
        {
            if (match.Entry.Sha256.Length == 64 && presentHashes.Contains(match.Entry.Sha256))
            {
                continue;
            }

            try
            {
                var (record, _) = manager.ImportPackage(match.Path);
                presentHashes.Add(record.Sha256);
                imported++;
            }
            catch (Exception exception) when (exception is PackageException or IOException or UnauthorizedAccessException)
            {
                warnings.Add($"{match.Entry.Name}: {exception.Message}");
            }
        }

        ModpackApplyResult applied = manager.ApplyModpack(document);
        var missing = applied.Missing.Select(entry => entry.Name).ToList();
        warnings.AddRange(applied.Warnings);
        return new CollectionInstallResult(imported, applied.Applied, missing, warnings.Distinct(StringComparer.Ordinal).ToList());
    }
}
