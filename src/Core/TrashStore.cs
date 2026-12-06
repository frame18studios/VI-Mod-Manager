using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using ViModManager.Models;

namespace ViModManager.Core;

/// <summary>
/// A local recycle bin for data the app would otherwise delete. Files and folders are moved, not
/// copied, so until the bin is emptied the space is still occupied and the operation is reversible.
/// Every path is resolved inside the private trash directory before it is touched.
/// </summary>
public sealed class TrashStore
{
    private readonly JsonStore<TrashDatabase> _store;

    public string TrashDir { get; }

    public TrashStore(JsonStore<TrashDatabase> store, string trashDir)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        TrashDir = Path.GetFullPath(trashDir);
        Directory.CreateDirectory(TrashDir);
    }

    public static TrashStore ForDataDirectory(string dataDirectory) =>
        new(
            new JsonStore<TrashDatabase>(Path.Combine(dataDirectory, "trash.json")),
            Path.Combine(dataDirectory, "trash"));

    public IReadOnlyList<TrashEntry> List() =>
        _store.Current.Entries
            .OrderByDescending(entry => entry.Time, StringComparer.Ordinal)
            .ToList();

    public long TotalBytes() => _store.Current.Entries.Sum(entry => entry.Bytes);

    public TrashEntry MoveFile(
        string kind,
        string label,
        string sourcePath,
        string originalPath,
        string detail = "")
    {
        string source = Path.GetFullPath(sourcePath);
        if (!File.Exists(source))
        {
            throw new FileNotFoundException("The file to move into the trash is missing.", source);
        }

        string id = Guid.NewGuid().ToString("N");
        string trashName = id + Path.GetExtension(source);
        string target = Paths.ResolveWithin(TrashDir, trashName);
        Directory.CreateDirectory(TrashDir);
        long bytes = new FileInfo(source).Length;
        File.Move(source, target);

        var entry = new TrashEntry
        {
            Id = id,
            Time = Now(),
            Kind = kind,
            Label = label,
            OriginalPath = Path.GetFullPath(originalPath),
            TrashName = trashName,
            Bytes = bytes,
            Detail = detail,
        };

        _store.Update(database => database.Entries.Insert(0, entry));
        return entry;
    }

    public TrashEntry MoveDirectory(
        string kind,
        string label,
        string sourceDirectory,
        string originalPath,
        string detail = "")
    {
        string source = Path.GetFullPath(sourceDirectory);
        if (!Directory.Exists(source))
        {
            throw new DirectoryNotFoundException("The folder to move into the trash is missing.");
        }

        string id = Guid.NewGuid().ToString("N");
        string target = Paths.ResolveWithin(TrashDir, id);
        Directory.CreateDirectory(TrashDir);
        long bytes = DirectoryBytes(source);
        Directory.Move(source, target);

        var entry = new TrashEntry
        {
            Id = id,
            Time = Now(),
            Kind = kind,
            Label = label,
            OriginalPath = Path.GetFullPath(originalPath),
            TrashName = id,
            IsDirectory = true,
            Bytes = bytes,
            Detail = detail,
        };

        _store.Update(database => database.Entries.Insert(0, entry));
        return entry;
    }

    public string PathFor(TrashEntry entry) => Paths.ResolveWithin(TrashDir, entry.TrashName);

    /// <summary>Moves one entry back to an exact destination chosen by the caller.</summary>
    public void RestoreTo(TrashEntry entry, string destination)
    {
        string source = PathFor(entry);
        string target = Path.GetFullPath(destination);
        if (entry.IsDirectory)
        {
            if (!Directory.Exists(source))
            {
                throw new DirectoryNotFoundException("The trashed folder is no longer available.");
            }

            if (Directory.Exists(target))
            {
                if (Directory.EnumerateFileSystemEntries(target).Any())
                {
                    throw new IOException($"The restore destination already exists: {target}");
                }

                // An empty placeholder at the destination is safe to replace.
                Directory.Delete(target);
            }

            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            Directory.Move(source, target);
        }
        else
        {
            if (!File.Exists(source))
            {
                throw new FileNotFoundException("The trashed file is no longer available.", source);
            }

            if (File.Exists(target))
            {
                throw new IOException($"The restore destination already exists: {target}");
            }

            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Move(source, target);
        }

        _store.Update(database => database.Entries.RemoveAll(candidate =>
            string.Equals(candidate.Id, entry.Id, StringComparison.Ordinal)));
    }

    public void Delete(TrashEntry entry)
    {
        string path = PathFor(entry);
        if (entry.IsDirectory)
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, true);
            }
        }
        else if (File.Exists(path))
        {
            File.Delete(path);
        }

        _store.Update(database => database.Entries.RemoveAll(candidate =>
            string.Equals(candidate.Id, entry.Id, StringComparison.Ordinal)));
    }

    public void Empty()
    {
        foreach (TrashEntry entry in _store.Current.Entries.ToList())
        {
            try
            {
                Delete(entry);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                AppLog.Warn($"A trash entry could not be removed: {exception.Message}");
            }
        }
    }

    /// <summary>
    /// Applies retention: drops entries older than <paramref name="retentionDays"/> (0 disables)
    /// and keeps only the newest <paramref name="maxItems"/> (0 is unlimited). Never blocks.
    /// </summary>
    public void Prune(int retentionDays, int maxItems)
    {
        var entries = _store.Current.Entries
            .OrderByDescending(entry => entry.Time, StringComparer.Ordinal)
            .ToList();

        var doomed = new List<TrashEntry>();
        if (retentionDays > 0)
        {
            string cutoff = DateTimeOffset.Now.AddDays(-retentionDays)
                .ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture);
            doomed.AddRange(entries.Where(entry =>
                string.Compare(entry.Time, cutoff, StringComparison.Ordinal) < 0));
        }

        if (maxItems > 0 && entries.Count > maxItems)
        {
            doomed.AddRange(entries.Skip(maxItems));
        }

        foreach (TrashEntry entry in doomed.DistinctBy(entry => entry.Id))
        {
            try
            {
                Delete(entry);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                AppLog.Warn($"A trash entry could not be pruned: {exception.Message}");
            }
        }
    }

    private static string Now() =>
        DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture);

    private static long DirectoryBytes(string directory)
    {
        long total = 0;
        try
        {
            foreach (string file in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories))
            {
                try
                {
                    total += new FileInfo(file).Length;
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    // A file that vanished while measuring contributes nothing.
                }
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // An unreadable folder is still moved; its size is simply unknown.
        }

        return total;
    }
}
