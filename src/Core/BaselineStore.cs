using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using ViModManager.Models;

namespace ViModManager.Core;

/// <summary>
/// Persists the original target-file bytes recorded by the first deployment of each package.
/// Detection never writes to the target: a changed or missing file is reported so the caller can
/// block the destructive action and surface a warning.
/// </summary>
public sealed class BaselineStore
{
    private readonly JsonStore<BaselineDatabase> _store;

    public BaselineStore(JsonStore<BaselineDatabase> store)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
    }

    public static BaselineStore ForDataDirectory(string dataDirectory) =>
        new(new JsonStore<BaselineDatabase>(Path.Combine(dataDirectory, "baselines.json")));

    public IReadOnlyList<BaselineRecord> List() =>
        _store.Current.Baselines
            .OrderByDescending(record => record.CreatedAt, StringComparer.Ordinal)
            .ToList();

    public BaselineRecord? Find(string modId, string? targetDir = null) =>
        _store.Current.Baselines.FirstOrDefault(record =>
            string.Equals(record.ModId, modId, StringComparison.Ordinal)
            && (targetDir is null || TargetMatches(record, targetDir)));

    private static bool TargetMatches(BaselineRecord record, string targetDir)
    {
        try
        {
            return string.Equals(
                Path.GetFullPath(record.TargetDir),
                Path.GetFullPath(targetDir),
                StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }

    /// <summary>
    /// Stores the deployment's current hashes while keeping the original bytes already recorded for
    /// a destination. A replacement therefore keeps the true pre-first-install baseline. Baselines
    /// are keyed by package and target, so deploying one package to two folders keeps both.
    /// </summary>
    public void Capture(ModRecord mod, string targetDir)
    {
        BaselineRecord? existing = Find(mod.Id, targetDir);
        var originals = existing?.Files
            .ToDictionary(file => file.Destination, StringComparer.OrdinalIgnoreCase)
            ?? new Dictionary<string, BaselineFile>(StringComparer.OrdinalIgnoreCase);

        var files = new List<BaselineFile>();
        foreach (InstalledFile installed in mod.InstalledFiles)
        {
            originals.TryGetValue(installed.Destination, out BaselineFile? prior);
            files.Add(new BaselineFile
            {
                Destination = installed.Destination,
                OriginalExisted = prior?.OriginalExisted ?? !string.IsNullOrWhiteSpace(installed.Backup),
                OriginalHash = prior?.OriginalHash ?? installed.BackupHash,
                DeployedHash = installed.InstalledHash,
            });
        }

        var record = new BaselineRecord
        {
            Id = mod.InstallId ?? existing?.Id ?? Guid.NewGuid().ToString("N"),
            ModId = mod.Id,
            ModName = mod.Name,
            Package = mod.Package,
            PackageHash = mod.Sha256,
            TargetDir = Path.GetFullPath(targetDir),
            CreatedAt = existing?.CreatedAt
                ?? DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture),
            Files = files,
        };

        _store.Update(database =>
        {
            int index = database.Baselines.FindIndex(candidate =>
                string.Equals(candidate.ModId, mod.Id, StringComparison.Ordinal)
                && TargetMatches(candidate, targetDir));
            if (index >= 0)
            {
                database.Baselines[index] = record;
            }
            else
            {
                database.Baselines.Insert(0, record);
            }
        });
    }

    /// <summary>Refreshes the deployed hashes after a repair without touching the originals.</summary>
    public void UpdateDeployedHashes(string modId, IEnumerable<InstalledFile> files, string? targetDir = null)
    {
        BaselineRecord? record = Find(modId, targetDir);
        if (record is null)
        {
            return;
        }

        var deployed = files.ToDictionary(file => file.Destination, StringComparer.OrdinalIgnoreCase);
        _store.Update(database =>
        {
            BaselineRecord? current = database.Baselines.FirstOrDefault(candidate =>
                string.Equals(candidate.ModId, modId, StringComparison.Ordinal)
                && (targetDir is null || TargetMatches(candidate, targetDir)));
            if (current is null)
            {
                return;
            }

            foreach (BaselineFile file in current.Files)
            {
                if (deployed.TryGetValue(file.Destination, out InstalledFile? installed))
                {
                    file.DeployedHash = installed.InstalledHash;
                }
            }
        });
    }

    /// <summary>Removes one target's baseline, or every baseline for the package when target is null.</summary>
    public void Remove(string modId, string? targetDir = null) =>
        _store.Update(database => database.Baselines.RemoveAll(record =>
            string.Equals(record.ModId, modId, StringComparison.Ordinal)
            && (targetDir is null || TargetMatches(record, targetDir))));

    private static string NormalizeRelative(string path) =>
        path.Replace('\\', '/').TrimEnd('/').Trim();

    /// <summary>
    /// Transfers the original-file record for a shadowed destination to the package that now holds
    /// the real baseline, so a later check still knows what existed before any deployment.
    /// </summary>
    public void Rebase(string destination, string ownerModId, string? originalHash, bool existed, string? targetDir = null)
    {
        BaselineRecord? owner = Find(ownerModId, targetDir);
        if (owner is null)
        {
            return;
        }

        _store.Update(database =>
        {
            BaselineRecord? current = database.Baselines.FirstOrDefault(record =>
                string.Equals(record.ModId, ownerModId, StringComparison.Ordinal)
                && (targetDir is null || TargetMatches(record, targetDir)));
            BaselineFile? file = current?.Files.FirstOrDefault(candidate =>
                string.Equals(candidate.Destination, destination, StringComparison.OrdinalIgnoreCase));
            if (file is null)
            {
                return;
            }

            file.OriginalExisted = existed;
            file.OriginalHash = originalHash;
        });
    }

    /// <summary>
    /// Reports deployed files that no longer match the deployment baseline and are not simply the
    /// original file put back. Returned paths are never modified.
    /// </summary>
    public BaselineDrift Detect(ModRecord mod, string targetDir)
    {
        var drift = new BaselineDrift();
        BaselineRecord? record = Find(mod.Id, targetDir);
        if (record is null || string.IsNullOrWhiteSpace(targetDir) || !Directory.Exists(targetDir))
        {
            return drift;
        }

        // Prefer the live record's deployed hash; it stays in sync after config sync/repair.
        var deployed = mod.InstalledFiles
            .Where(file => !string.Equals(file.Kind, "shadowed", StringComparison.OrdinalIgnoreCase))
            .ToDictionary(file => NormalizeRelative(file.Destination), StringComparer.OrdinalIgnoreCase);

        foreach (BaselineFile file in record.Files)
        {
            string normalizedDestination = NormalizeRelative(file.Destination);
            // Shadowed destinations are owned by another package; they are not our drift.
            if (mod.InstalledFiles.Any(installed =>
                string.Equals(installed.Destination, file.Destination, StringComparison.OrdinalIgnoreCase)
                && string.Equals(installed.Kind, "shadowed", StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            string expected = deployed.TryGetValue(normalizedDestination, out InstalledFile? live)
                ? live.InstalledHash
                : file.DeployedHash;

            if (string.IsNullOrWhiteSpace(expected))
            {
                continue;
            }

            try
            {
                string destination = Paths.ResolveWithin(targetDir, file.Destination);
                if (!File.Exists(destination))
                {
                    drift.Files.Add(new BaselineDriftFile(file.Destination, "missing", expected, null));
                    continue;
                }

                string actual = Hashing.Sha256File(destination);
                if (string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                // The original bytes being back on disk is a restored file, not unsafe drift.
                if (file.OriginalExisted
                    && !string.IsNullOrWhiteSpace(file.OriginalHash)
                    && string.Equals(actual, file.OriginalHash, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                drift.Files.Add(new BaselineDriftFile(file.Destination, "changed", expected, actual));
            }
            catch (Exception exception) when (
                exception is IOException or UnauthorizedAccessException or PackageException)
            {
                drift.Files.Add(new BaselineDriftFile(file.Destination, "missing", expected, null));
            }
        }

        return drift;
    }
}
