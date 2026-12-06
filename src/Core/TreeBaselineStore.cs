using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using ViModManager.Models;

namespace ViModManager.Core;

/// <summary>A target-folder difference from the recorded pristine snapshot.</summary>
public sealed record TreeBaselineChange(string Path, string State, string? Owner);

/// <summary>
/// Read-only comparison with a recorded tree. <c>State</c> is added, removed or changed; Owner is
/// the installed package that claims the path, when one does.
/// </summary>
public sealed record TreeBaselineDiff(
    bool HasBaseline,
    string CreatedAt,
    int Unchanged,
    IReadOnlyList<TreeBaselineChange> Changes);

/// <summary>
/// A metadata-only fingerprint tree of a target folder, used to answer "is this folder clean?".
/// Capture is explicit; nothing is recorded automatically, and verification never writes.
/// </summary>
public sealed class TreeBaselineStore
{
    public const long HashLimitBytes = 1L * 1024 * 1024;
    public const int MaxFiles = 250_000;

    private readonly JsonStore<TreeBaselineDatabase> _store;

    public TreeBaselineStore(JsonStore<TreeBaselineDatabase> store) =>
        _store = store ?? throw new ArgumentNullException(nameof(store));

    public static TreeBaselineStore ForDataDirectory(string dataDirectory) =>
        new(new JsonStore<TreeBaselineDatabase>(Path.Combine(dataDirectory, "tree-baseline.json")));

    public TreeBaselineRecord? Find(string targetDir)
    {
        string normalized = Normalize(targetDir);
        return _store.Current.Targets.FirstOrDefault(record =>
            string.Equals(Normalize(record.TargetDir), normalized, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Records the current folder. Call this while the folder is in the state you trust.</summary>
    public TreeBaselineRecord Capture(string targetDir)
    {
        string root = Path.GetFullPath(targetDir);
        if (!Directory.Exists(root))
        {
            throw new PackageException("The folder to record does not exist.");
        }

        var files = new List<TreeBaselineFile>();
        foreach (string file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
        {
            if (files.Count >= MaxFiles)
            {
                throw new PackageException($"That folder has more than {MaxFiles:N0} files; a partial snapshot would be misleading.");
            }

            try
            {
                var info = new FileInfo(file);
                string relative = Path.GetRelativePath(root, file).Replace('\\', '/');
                string? hash = null;
                if (info.Length <= HashLimitBytes)
                {
                    hash = Hashing.Sha256File(file);
                }

                files.Add(new TreeBaselineFile
                {
                    Path = relative,
                    Size = info.Length,
                    Hash = hash,
                });
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // A file that disappears during capture is simply not part of the snapshot.
            }
        }

        var record = new TreeBaselineRecord
        {
            TargetDir = root,
            CreatedAt = DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
            Files = files.OrderBy(file => file.Path, StringComparer.OrdinalIgnoreCase).ToList(),
        };

        _store.Update(database =>
        {
            int index = database.Targets.FindIndex(candidate =>
                string.Equals(Normalize(candidate.TargetDir), Normalize(root), StringComparison.OrdinalIgnoreCase));
            if (index >= 0)
            {
                database.Targets[index] = record;
            }
            else
            {
                database.Targets.Insert(0, record);
            }
        });

        return record;
    }

    public void Remove(string targetDir)
    {
        string normalized = Normalize(targetDir);
        _store.Update(database => database.Targets.RemoveAll(record =>
            string.Equals(Normalize(record.TargetDir), normalized, StringComparison.OrdinalIgnoreCase)));
    }

    public TreeBaselineDiff Verify(
        string targetDir,
        IReadOnlyDictionary<string, string>? owners = null)
    {
        TreeBaselineRecord? record = Find(targetDir);
        if (record is null)
        {
            return new TreeBaselineDiff(false, "", 0, Array.Empty<TreeBaselineChange>());
        }

        string root = Path.GetFullPath(targetDir);
        if (!Directory.Exists(root))
        {
            throw new PackageException("The recorded folder no longer exists.");
        }

        owners ??= new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var expected = record.Files.ToDictionary(file => file.Path, StringComparer.OrdinalIgnoreCase);
        var changes = new List<TreeBaselineChange>();
        int unchanged = 0;

        var present = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
        {
            if (present.Count >= MaxFiles)
            {
                throw new PackageException($"That folder has more than {MaxFiles:N0} files; the comparison was stopped.");
            }

            string relative;
            FileInfo info;
            try
            {
                relative = Path.GetRelativePath(root, file).Replace('\\', '/');
                info = new FileInfo(file);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            present.Add(relative);
            owners.TryGetValue(relative, out string? owner);

            if (!expected.TryGetValue(relative, out TreeBaselineFile? baseline))
            {
                changes.Add(new TreeBaselineChange(relative, "added", owner));
                continue;
            }

            bool changed = baseline.Size != info.Length;
            if (!changed && baseline.Hash is not null)
            {
                try
                {
                    changed = !string.Equals(Hashing.Sha256File(file), baseline.Hash, StringComparison.OrdinalIgnoreCase);
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    changed = true;
                }
            }

            if (changed)
            {
                changes.Add(new TreeBaselineChange(relative, "changed", owner));
            }
            else
            {
                unchanged++;
            }
        }

        foreach (TreeBaselineFile file in record.Files)
        {
            if (!present.Contains(file.Path))
            {
                owners.TryGetValue(file.Path, out string? owner);
                changes.Add(new TreeBaselineChange(file.Path, "removed", owner));
            }
        }

        return new TreeBaselineDiff(true, record.CreatedAt, unchanged, changes);
    }

    private static string Normalize(string path) =>
        Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
}
