using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace ViModManager.Core;

/// <summary>The values to write after reconciling a generated config with the file on disk.</summary>
public sealed record ConfigMergeResult(
    JsonObject Values,
    bool Changed,
    IReadOnlyList<string> Notes);

/// <summary>
/// Updates package-owned keys in an existing JSON config while leaving every other key untouched.
/// The existing file is read under hard byte, depth and key-count limits; anything outside those
/// bounds is replaced instead of parsed, never loaded into memory without limit.
/// </summary>
public static class ConfigMerge
{
    public const long MaxExistingBytes = 4L * 1024 * 1024;
    public const int MaxExistingKeys = 4096;
    private const int MaxDepth = 32;

    private static readonly JsonDocumentOptions ParseOptions = new()
    {
        MaxDepth = MaxDepth,
        AllowTrailingCommas = true,
        CommentHandling = JsonCommentHandling.Skip,
    };

    /// <summary>
    /// Copies the existing top-level keys, then applies the generated values over them. Only keys
    /// owned by the package (declared settings plus saved custom entries) can change.
    /// </summary>
    public static ConfigMergeResult Merge(JsonObject generated, string destination)
    {
        ArgumentNullException.ThrowIfNull(generated);

        var notes = new List<string>();
        JsonObject? existing = Read(destination, notes);
        if (existing is null)
        {
            return new ConfigMergeResult(generated, true, notes);
        }

        var merged = new JsonObject();
        foreach (var pair in existing)
        {
            merged[pair.Key] = pair.Value?.DeepClone();
        }

        bool changed = false;
        foreach (var pair in generated)
        {
            if (!JsonNode.DeepEquals(merged[pair.Key], pair.Value))
            {
                changed = true;
            }

            merged[pair.Key] = pair.Value?.DeepClone();
        }

        return new ConfigMergeResult(merged, changed, notes);
    }

    private static JsonObject? Read(string destination, List<string> notes)
    {
        if (!File.Exists(destination))
        {
            return null;
        }

        try
        {
            using var stream = new FileStream(destination, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            if (stream.Length > MaxExistingBytes)
            {
                notes.Add($"The existing config is larger than {MaxExistingBytes} bytes and was replaced instead of merged.");
                return null;
            }

            int size = (int)stream.Length;
            if (size == 0)
            {
                notes.Add("The existing config is empty and was replaced instead of merged.");
                return null;
            }

            byte[] bytes = new byte[size];
            int offset = 0;
            while (offset < bytes.Length)
            {
                int read = stream.Read(bytes, offset, bytes.Length - offset);
                if (read == 0)
                {
                    break;
                }

                offset += read;
            }

            // A UTF-8 BOM is legal for hand-edited configs but not for System.Text.Json's byte reader.
            int start = offset >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF ? 3 : 0;
            JsonNode? node = JsonNode.Parse(bytes.AsSpan(start, offset - start), null, ParseOptions);
            if (node is not JsonObject obj)
            {
                notes.Add("The existing config is not a JSON object and was replaced instead of merged.");
                return null;
            }

            if (obj.Count > MaxExistingKeys)
            {
                notes.Add($"The existing config has more than {MaxExistingKeys} top-level keys and was replaced instead of merged.");
                return null;
            }

            return obj;
        }
        catch (JsonException)
        {
            notes.Add("The existing config is not valid JSON and was replaced instead of merged.");
            return null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            notes.Add("The existing config could not be read and was replaced instead of merged.");
            return null;
        }
    }
}
