using System;
using System.Collections.Generic;
using System.IO;
using ViModManager.Models;

namespace ViModManager.Core;

/// <summary>
/// Persists exactly one reversible operation. A newer destructive action replaces the previous
/// record, which is what "one-step undo" means: the last action can be reversed, nothing older.
/// Files that must be restored are copied into a private snapshot folder before they change.
/// </summary>
public sealed class UndoStore
{
    private readonly JsonStore<UndoDatabase> _store;

    public string UndoDir { get; }

    public UndoStore(JsonStore<UndoDatabase> store, string undoDir)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        UndoDir = Path.GetFullPath(undoDir);
        Directory.CreateDirectory(UndoDir);
    }

    public static UndoStore ForDataDirectory(string dataDirectory) =>
        new(
            new JsonStore<UndoDatabase>(Path.Combine(dataDirectory, "undo.json")),
            Path.Combine(dataDirectory, "undo"));

    public UndoRecord? Last => _store.Current.Last;

    public string CreateSnapshotDirectory(string id)
    {
        string directory = Paths.ResolveWithin(UndoDir, id);
        Directory.CreateDirectory(directory);
        return directory;
    }

    public void Record(UndoRecord record)
    {
        _store.Update(database => database.Last = record);
    }

    /// <summary>Forgets the record and removes its snapshot bytes.</summary>
    public void Clear()
    {
        UndoRecord? last = _store.Current.Last;
        _store.Update(database => database.Last = null);
        if (last is not null)
        {
            DeleteSnapshot(last.Id);
        }
    }

    public void DeleteSnapshot(string id)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            return;
        }

        try
        {
            string directory = Paths.ResolveWithin(UndoDir, id);
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, true);
            }
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or PackageException)
        {
            AppLog.Warn($"An undo snapshot could not be removed: {exception.Message}");
        }
    }

    /// <summary>Removes snapshot folders that no longer belong to the current record.</summary>
    public void PruneExcept(string? keepId)
    {
        try
        {
            foreach (string directory in Directory.EnumerateDirectories(UndoDir))
            {
                string name = Path.GetFileName(directory);
                if (!string.Equals(name, keepId, StringComparison.Ordinal))
                {
                    try
                    {
                        Directory.Delete(directory, true);
                    }
                    catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                    {
                        AppLog.Warn($"Stale undo snapshot '{name}' could not be removed: {exception.Message}");
                    }
                }
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // A snapshot sweep is best-effort and never blocks the recorded operation.
        }
    }
}
