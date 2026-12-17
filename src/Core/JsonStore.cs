using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace ViModManager.Core;

/// <summary>
/// A small atomic JSON document store. New documents are written inside the versioned
/// <see cref="DataSchema"/> envelope; unversioned v0.3-v0.5 documents are read as schema 0 and
/// migrated by the next normal save. A newer document is never rewritten or quarantined.
/// </summary>
public sealed class JsonStore<T> where T : class, new()
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        // Settings use double.NaN for "no saved window position"; keep that round-trippable.
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
    };

    private static readonly HashSet<string> KnownProperties = typeof(T)
        .GetProperties(BindingFlags.Instance | BindingFlags.Public)
        .Select(property => JsonNamingPolicy.CamelCase.ConvertName(property.Name))
        .ToHashSet(StringComparer.OrdinalIgnoreCase);

    private readonly object _gate = new();
    private Dictionary<string, JsonElement> _unknownProperties = new(StringComparer.OrdinalIgnoreCase);

    public string FilePath { get; }
    public T Current { get; private set; }

    public JsonStore(string filePath)
    {
        FilePath = Path.GetFullPath(filePath);
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        Current = Read();
    }

    private T Read()
    {
        try
        {
            DataSchemaReadResult schema = DataSchema.Read(FilePath);
            switch (schema.Status)
            {
                case DataSchemaStatus.Missing:
                {
                    var fresh = new T();
                    Write(fresh);
                    return fresh;
                }
                case DataSchemaStatus.Newer:
                    throw new UnsupportedDataSchemaException(
                        FilePath,
                        schema.Version,
                        "This data file was created by a newer VI Mod Manager build and was not changed. Open it with that build or choose a different data root.");
                case DataSchemaStatus.Invalid:
                    throw new DataSchemaException(
                        FilePath,
                        "This data file has an invalid schema marker and was not changed: " + schema.Error);
                case DataSchemaStatus.Unreadable:
                    throw new JsonException(schema.Error ?? "The data file is unreadable.");
                case DataSchemaStatus.Legacy:
                case DataSchemaStatus.Current:
                    break;
                default:
                    throw new JsonException("The data file has an unknown schema state.");
            }

            JsonElement data = schema.Data
                ?? throw new JsonException("The data file contains no object.");

            // Stepwise migration (0 -> 1). Unknown fields are preserved; nothing is rewritten until
            // a normal save.
            JsonElement migrated = DataSchema.Migrate(data, schema.Version, DataSchema.CurrentVersion, FilePath);

            T value = migrated.Deserialize<T>(Options) ?? new T();
            _unknownProperties = ReadUnknownProperties(migrated);
            return value;
        }
        catch (Exception exception) when (exception is JsonException or IOException or UnauthorizedAccessException)
        {
            // Never silently destroy user data: park the damaged document and start clean. Newer,
            // invalid-schema and unreadable-version cases are handled above and never reach this.
            Quarantine();
            var fresh = new T();
            Write(fresh);
            return fresh;
        }
    }

    private static Dictionary<string, JsonElement> ReadUnknownProperties(JsonElement data)
    {
        var unknown = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
        foreach (JsonProperty property in data.EnumerateObject())
        {
            if (!KnownProperties.Contains(property.Name))
            {
                unknown[property.Name] = property.Value.Clone();
            }
        }

        return unknown;
    }

    private void Quarantine()
    {
        try
        {
            if (!File.Exists(FilePath))
            {
                return;
            }

            string stamp = DateTimeOffset.Now.ToString("yyyyMMdd-HHmmss", System.Globalization.CultureInfo.InvariantCulture);
            string target = $"{FilePath}.corrupt-{stamp}";
            int suffix = 1;
            while (File.Exists(target))
            {
                target = $"{FilePath}.corrupt-{stamp}-{suffix++}";
            }

            File.Move(FilePath, target);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // A locked or unwritable file cannot be quarantined; the fresh store still works in memory.
        }
    }

    private void Write(T value)
    {
        JsonObject data = JsonSerializer.SerializeToNode(value, Options) as JsonObject
            ?? throw new JsonException("The data document must serialize to a JSON object.");
        foreach (var (name, unknownValue) in _unknownProperties)
        {
            if (!data.ContainsKey(name))
            {
                data[name] = JsonNode.Parse(unknownValue.GetRawText());
            }
        }

        JsonObject envelope = DataSchema.CreateEnvelope(data);
        string temp = Path.Combine(
            Path.GetDirectoryName(FilePath)!,
            $".{Path.GetFileName(FilePath)}-{Guid.NewGuid():N}.tmp");
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, envelope, Options);
                stream.Flush(true);
            }

            File.Move(temp, FilePath, true);
        }
        finally
        {
            TryDelete(temp);
        }
    }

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
            // Never mask the original failure with a cleanup failure.
        }
    }

    public void Save()
    {
        lock (_gate)
        {
            Write(Current);
        }
    }

    /// <summary>Replaces the in-memory document and persists it atomically (used by undo).</summary>
    public void Restore(T value)
    {
        lock (_gate)
        {
            Current = value;
            _unknownProperties = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
            Write(Current);
        }
    }

    public void Update(Action<T> mutate)
    {
        lock (_gate)
        {
            mutate(Current);
            Write(Current);
        }
    }
}
