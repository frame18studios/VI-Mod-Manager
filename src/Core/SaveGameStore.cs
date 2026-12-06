using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ViModManager.Core;

/// <summary>A saved copy of one game save folder for a profile.</summary>
public sealed record SaveBackupInfo(
    string Id,
    string ProfileId,
    string Time,
    string Label,
    string Folder,
    long Bytes,
    int Files,
    string SourcePath);

public sealed class SaveBackupFile
{
    public string RelativePath { get; set; } = "";
    public string Sha256 { get; set; } = "";
    public long Bytes { get; set; }
}

public sealed class SaveBackupManifest
{
    public string Id { get; set; } = "";
    public string ProfileId { get; set; } = "";
    public string Time { get; set; } = "";
    public string Label { get; set; } = "";
    public string SourcePath { get; set; } = "";
    public List<SaveBackupFile> Files { get; set; } = new();
}

/// <summary>
/// Per-profile backups of a game save folder. A restore first backs up the current folder, so it is
/// itself reversible, and it verifies every file's SHA-256 before writing. Reparse points are never
/// followed, and nothing leaves the local data root.
/// </summary>
public sealed class SaveGameStore
{
    public const string ManifestFileName = "backup.json";

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly string _root;

    public SaveGameStore(string dataDirectory)
    {
        _root = Path.GetFullPath(Path.Combine(dataDirectory, "save-backups"));
    }

    public string BackupRoot => _root;

    private static readonly EnumerationOptions CopyOptions = new()
    {
        RecurseSubdirectories = true,
        IgnoreInaccessible = true,
        AttributesToSkip = FileAttributes.ReparsePoint,
        ReturnSpecialDirectories = false,
    };

    public SaveBackupInfo Backup(string profileId, string saveFolder, string? label = null)
    {
        string source = Path.GetFullPath(saveFolder);
        if (!Directory.Exists(source))
        {
            throw new DirectoryNotFoundException("The save folder does not exist: " + source);
        }

        if (IsWithin(_root, source))
        {
            throw new InvalidOperationException("Refusing to back up the backup folder itself.");
        }

        string safeProfile = SafeProfile(profileId);
        string id = DateTimeOffset.Now.ToString("yyyyMMdd-HHmmss", System.Globalization.CultureInfo.InvariantCulture)
            + "-" + Guid.NewGuid().ToString("N")[..8];
        Directory.CreateDirectory(_root);
        string folder = Paths.ResolveWithin(_root, Path.Combine(safeProfile, id));
        Directory.CreateDirectory(folder);

        var manifest = new SaveBackupManifest
        {
            Id = id,
            ProfileId = profileId,
            Time = DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture),
            Label = label ?? "",
            SourcePath = source,
        };

        foreach (string file in Directory.EnumerateFiles(source, "*", CopyOptions))
        {
            string relative = Path.GetRelativePath(source, file);
            string destination = Paths.ResolveWithin(folder, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.Copy(file, destination, overwrite: false);
            manifest.Files.Add(new SaveBackupFile
            {
                RelativePath = relative.Replace('\\', '/'),
                Sha256 = Hashing.Sha256File(destination),
                Bytes = new FileInfo(destination).Length,
            });
        }

        File.WriteAllText(Path.Combine(folder, ManifestFileName), JsonSerializer.Serialize(manifest, Json));
        return ToInfo(manifest, folder);
    }

    public IReadOnlyList<SaveBackupInfo> List(string profileId)
    {
        string folder = Path.Combine(_root, SafeProfile(profileId));
        if (!Directory.Exists(folder))
        {
            return Array.Empty<SaveBackupInfo>();
        }

        var result = new List<SaveBackupInfo>();
        foreach (string directory in Directory.EnumerateDirectories(folder))
        {
            SaveBackupManifest? manifest = ReadManifest(directory);
            if (manifest is not null)
            {
                result.Add(ToInfo(manifest, directory));
            }
        }

        return result
            .OrderByDescending(info => info.Time, StringComparer.Ordinal)
            .ToList();
    }

    public SaveBackupInfo Restore(string profileId, string backupId, string saveFolder)
    {
        string sourceFolder = FindFolder(profileId, backupId)
            ?? throw new FileNotFoundException("That save backup no longer exists.");
        SaveBackupManifest manifest = ReadManifest(sourceFolder)
            ?? throw new InvalidDataException("The save backup manifest is missing or unreadable.");

        string destination = Path.GetFullPath(saveFolder);
        Directory.CreateDirectory(destination);

        // Restore is reversible: keep the current save folder before overwriting it.
        SaveBackupInfo? safety = null;
        if (Directory.EnumerateFileSystemEntries(destination).Any())
        {
            safety = Backup(profileId, destination, "before restore");
        }

        foreach (SaveBackupFile file in manifest.Files)
        {
            string source = Paths.ResolveWithin(sourceFolder, file.RelativePath);
            if (!File.Exists(source))
            {
                throw new FileNotFoundException("A file in the save backup is missing: " + file.RelativePath);
            }

            if (!string.Equals(Hashing.Sha256File(source), file.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException("The save backup is damaged: " + file.RelativePath);
            }

            string target = Paths.ResolveWithin(destination, file.RelativePath);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(source, target, overwrite: true);
        }

        return ToInfo(manifest, sourceFolder) with
        {
            SourcePath = destination,
            Label = safety is null ? manifest.Label : manifest.Label + " (previous folder backed up)",
        };
    }

    private string? FindFolder(string profileId, string backupId)
    {
        string folder = Path.Combine(_root, SafeProfile(profileId));
        if (!Directory.Exists(folder))
        {
            return null;
        }

        return Directory.EnumerateDirectories(folder)
            .FirstOrDefault(directory =>
                string.Equals(Path.GetFileName(directory), backupId, StringComparison.Ordinal));
    }

    private static SaveBackupManifest? ReadManifest(string folder)
    {
        string path = Path.Combine(folder, ManifestFileName);
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<SaveBackupManifest>(File.ReadAllText(path), Json);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    private static SaveBackupInfo ToInfo(SaveBackupManifest manifest, string folder) => new(
        manifest.Id,
        manifest.ProfileId,
        manifest.Time,
        manifest.Label,
        folder,
        manifest.Files.Sum(file => file.Bytes),
        manifest.Files.Count,
        manifest.SourcePath);

    private static string SafeProfile(string profileId)
    {
        string raw = string.IsNullOrWhiteSpace(profileId) ? "default" : profileId.Trim();
        string safe = new(raw.Select(character =>
            char.IsLetterOrDigit(character) || character is '-' or '_' ? character : '_').ToArray());
        return safe.Length == 0 || safe.All(character => character == '_') ? "default" : safe;
    }

    private static bool IsWithin(string root, string candidate)
    {
        string boundary = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        string prefix = boundary + Path.DirectorySeparatorChar;
        string full = Path.GetFullPath(candidate);
        return full.Equals(boundary, StringComparison.OrdinalIgnoreCase)
            || full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }
}
