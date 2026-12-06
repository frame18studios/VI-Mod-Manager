using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace ViModManager.Core;

/// <summary>
/// The on-disk app-data contract. Every JSON document owned by the app is written inside a
/// versioned envelope. Documents from v0.3-v0.5 have no envelope and are treated as schema 0;
/// they are read without rewriting until the next normal save. A newer root is never migrated,
/// quarantined or overwritten.
/// </summary>
public static class DataSchema
{
    public const int CurrentVersion = 1;

    public const string VersionProperty = "schemaVersion";
    public const string DataProperty = "data";

    public static readonly IReadOnlyList<string> RootFiles = new[]
    {
        "settings.json",
        "mods.json",
        "history.json",
        "profiles.json",
        "script-sets.json",
        "deployment-journal.json",
        "baselines.json",
        "tree-baseline.json",
        "game-sessions.json",
        "game-builds.json",
        "trash.json",
        "undo.json",
    };

    public static readonly JsonDocumentOptions DocumentOptions = new()
    {
        AllowTrailingCommas = true,
        CommentHandling = JsonCommentHandling.Skip,
    };

    public static DataSchemaReadResult Read(string filePath)
    {
        if (!File.Exists(filePath))
        {
            return new DataSchemaReadResult(DataSchemaStatus.Missing, 0, null, null);
        }

        string raw;
        try
        {
            raw = File.ReadAllText(filePath);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // A locked or unreadable file is not "no data" and not "corrupt JSON": let the caller
            // distinguish it. JsonStore treats it as a quarantinable problem; the journal blocks.
            throw;
        }

        try
        {
            using JsonDocument document = JsonDocument.Parse(raw, DocumentOptions);
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return new DataSchemaReadResult(
                    DataSchemaStatus.Unreadable,
                    0,
                    null,
                    "The document root is not a JSON object.");
            }

            if (!TryGetProperty(root, VersionProperty, out JsonElement versionElement))
            {
                // A v0.3-v0.5 store is the document itself, not an envelope.
                return new DataSchemaReadResult(
                    DataSchemaStatus.Legacy,
                    0,
                    root.Clone(),
                    null);
            }

            if (versionElement.ValueKind != JsonValueKind.Number
                || !versionElement.TryGetInt32(out int version)
                || version < 0)
            {
                return new DataSchemaReadResult(
                    DataSchemaStatus.Invalid,
                    0,
                    null,
                    $"{VersionProperty} must be a non-negative integer.");
            }

            if (version > CurrentVersion)
            {
                return new DataSchemaReadResult(
                    DataSchemaStatus.Newer,
                    version,
                    null,
                    $"The document uses {VersionProperty} {version}, but this build reads through {CurrentVersion}.");
            }

            if (!TryGetProperty(root, DataProperty, out JsonElement data)
                || data.ValueKind != JsonValueKind.Object)
            {
                return new DataSchemaReadResult(
                    DataSchemaStatus.Invalid,
                    version,
                    null,
                    $"A versioned document must contain a JSON object named '{DataProperty}'.");
            }

            return new DataSchemaReadResult(
                version == CurrentVersion ? DataSchemaStatus.Current : DataSchemaStatus.Legacy,
                version,
                data.Clone(),
                null);
        }
        catch (JsonException exception)
        {
            return new DataSchemaReadResult(
                DataSchemaStatus.Unreadable,
                0,
                null,
                exception.Message);
        }
    }

    /// <summary>Reads every known app-data document before any store can write to the root.</summary>
    public static DataSchemaRoot Inspect(string dataDirectory)
    {
        var files = new List<DataSchemaFile>();
        foreach (string name in RootFiles)
        {
            string path = Path.Combine(dataDirectory, name);
            DataSchemaReadResult result;
            try
            {
                result = Read(path);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // An unreadable document is not evidence of a newer schema; leave it to the owner.
                result = new DataSchemaReadResult(DataSchemaStatus.Unreadable, 0, null, exception.Message);
            }

            files.Add(new DataSchemaFile(path, result.Status, result.Version, result.Error));
        }

        return new DataSchemaRoot(files);
    }

    /// <summary>
    /// Blocks startup for a newer root or an explicit malformed schema marker. A plain corrupt
    /// document is left to the owning store, which preserves it and reports the quarantine instead
    /// of silently treating it as an empty root.
    /// </summary>
    public static void EnsureSupported(string dataDirectory)
    {
        DataSchemaRoot root = Inspect(dataDirectory);

        DataSchemaFile? newer = root.Files.FirstOrDefault(file => file.Status == DataSchemaStatus.Newer);
        if (newer is not null)
        {
            throw new UnsupportedDataSchemaException(
                newer.FilePath,
                newer.Version,
                "This data root was created by a newer VI Mod Manager build. Open it with that build or choose a different data root.");
        }

        DataSchemaFile? invalid = root.Files.FirstOrDefault(file => file.Status == DataSchemaStatus.Invalid);
        if (invalid is not null)
        {
            throw new DataSchemaException(
                invalid.FilePath,
                "This data root contains an invalid schema marker and was not changed: " + invalid.Error);
        }
    }

    /// <summary>
    /// Stepwise migration from a stored schema version to <see cref="CurrentVersion"/>. Unknown
    /// fields are left intact. Currently the only step is 0 (unversioned / version-0) → 1, which
    /// unwraps a legacy envelope if present; future versions add one ordered step at a time.
    /// </summary>
    public static JsonElement Migrate(JsonElement data, int fromVersion, int toVersion, string filePath)
    {
        if (fromVersion < 0)
        {
            throw new DataSchemaException(filePath, "Cannot migrate from a negative schema version.");
        }

        if (fromVersion > toVersion)
        {
            throw new UnsupportedDataSchemaException(
                filePath,
                fromVersion,
                $"The document uses schema {fromVersion}, which is newer than this build's schema {toVersion}.");
        }

        JsonElement current = data.Clone();
        for (int version = fromVersion; version < toVersion; version++)
        {
            current = MigrateStep(current, version, version + 1, filePath);
        }

        return current;
    }

    private static JsonElement MigrateStep(JsonElement data, int from, int to, string filePath)
    {
        if (from == 0 && to == 1)
        {
            // Legacy unversioned roots are already the document. A version-0 envelope unwraps to
            // its inner data. Any other field is preserved for the owning store.
            if (data.ValueKind == JsonValueKind.Object
                && data.TryGetProperty(VersionProperty, out _)
                && data.TryGetProperty(DataProperty, out JsonElement inner)
                && inner.ValueKind == JsonValueKind.Object)
            {
                return inner.Clone();
            }

            return data.Clone();
        }

        // No structural change for steps within schema 1.
        return data.Clone();
    }

    public static JsonObject CreateEnvelope(JsonNode data) => new()
    {
        [VersionProperty] = CurrentVersion,
        [DataProperty] = data,
    };

    public static JsonObject CreateEnvelope(object value, JsonSerializerOptions options) =>
        CreateEnvelope(JsonSerializer.SerializeToNode(value, options)
            ?? throw new JsonException("The document could not be serialized."));

    private static bool TryGetProperty(JsonElement element, string name, out JsonElement value)
    {
        if (element.TryGetProperty(name, out value))
        {
            return true;
        }

        foreach (JsonProperty property in element.EnumerateObject())
        {
            if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                value = property.Value;
                return true;
            }
        }

        value = default;
        return false;
    }
}

public enum DataSchemaStatus
{
    Missing,
    Legacy,
    Current,
    Newer,
    Invalid,
    Unreadable,
}

public sealed record DataSchemaReadResult(
    DataSchemaStatus Status,
    int Version,
    JsonElement? Data,
    string? Error);

public sealed record DataSchemaFile(
    string FilePath,
    DataSchemaStatus Status,
    int Version,
    string? Error);

public sealed record DataSchemaRoot(IReadOnlyList<DataSchemaFile> Files)
{
    public bool HasNewer => Files.Any(file => file.Status == DataSchemaStatus.Newer);

    public IReadOnlyList<DataSchemaFile> NewerFiles =>
        Files.Where(file => file.Status == DataSchemaStatus.Newer).ToList();
}

/// <summary>A data root is newer than this build. No write is attempted.</summary>
public sealed class UnsupportedDataSchemaException : Exception
{
    public UnsupportedDataSchemaException(string filePath, int version, string message)
        : base(message)
    {
        FilePath = filePath;
        Version = version;
    }

    public string FilePath { get; }
    public int Version { get; }
}

/// <summary>A schema envelope is structurally invalid. The root is blocked rather than replaced.</summary>
public sealed class DataSchemaException : Exception
{
    public DataSchemaException(string filePath, string message) : base(message)
    {
        FilePath = filePath;
    }

    public string FilePath { get; }
}
