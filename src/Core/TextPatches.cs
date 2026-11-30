using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml;
using System.Xml.Linq;

namespace ViModManager.Core;

/// <summary>
/// One manifest-declared patch: a safe relative file plus the keys this package sets in it.
/// Every other line, key and comment in the target file is preserved.
/// </summary>
public sealed record TextPatch(string File, JsonObject Set);

/// <summary>
/// Applies additive key/value patches to plain-text config files. Values are inert data: JSON keys
/// are dotted paths, INI keys are <c>Section.Key</c> (or a bare key before any section), and XML
/// keys are element paths such as <c>config/graphics/quality</c>. Files are read within a hard
/// bound, XML never resolves a DTD or entity, and an unparseable file fails the patch instead of
/// being replaced.
/// </summary>
public static class TextPatches
{
    public const int MaxPatchFiles = 32;
    public const int MaxKeysPerFile = 500;
    public const long MaxBytes = 4L * 1024 * 1024;
    private const int MaxKeyLength = 200;
    private const int MaxValueLength = 4000;
    private const int MaxDepth = 32;

    public static IReadOnlyList<TextPatch> Parse(JsonObject? manifest)
    {
        var patches = new List<TextPatch>();
        if (manifest?["patches"] is not JsonArray array)
        {
            return patches;
        }

        if (array.Count > MaxPatchFiles)
        {
            throw new PackageException($"A manifest can declare at most {MaxPatchFiles} patched files.");
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (JsonNode? node in array)
        {
            if (node is not JsonObject entry)
            {
                throw new PackageException("Each patches entry must be an object.");
            }

            string file = (entry["file"] as JsonValue)?.GetValue<string>()?.Trim() ?? "";
            if (file.Length == 0)
            {
                throw new PackageException("A patches entry needs a file path.");
            }

            file = Paths.SafeRelative(file);
            if (!seen.Add(file))
            {
                throw new PackageException($"The same file is patched twice: {file}.");
            }

            if (entry["set"] is not JsonObject set || set.Count == 0)
            {
                throw new PackageException($"The patch for {file} needs a non-empty set object.");
            }

            if (set.Count > MaxKeysPerFile)
            {
                throw new PackageException($"The patch for {file} has more than {MaxKeysPerFile} keys.");
            }

            var copy = new JsonObject();
            foreach (var pair in set)
            {
                string key = pair.Key.Trim();
                if (key.Length == 0 || key.Length > MaxKeyLength)
                {
                    throw new PackageException($"The patch for {file} has an invalid key.");
                }

                if (pair.Value is not JsonValue || pair.Value is JsonObject || pair.Value is JsonArray)
                {
                    throw new PackageException(
                        $"Patch value for '{key}' in {file} must be a string, number or boolean.");
                }

                string text = Scalar(pair.Value);
                if (text.Length > MaxValueLength)
                {
                    throw new PackageException($"Patch value for '{key}' in {file} is too long.");
                }

                copy[key] = pair.Value.DeepClone();
            }

            patches.Add(new TextPatch(file, copy));
        }

        return patches;
    }

    /// <summary>Returns the patched text, or throws when the file cannot be patched safely.</summary>
    public static string Apply(string file, string? existing, TextPatch patch)
    {
        string extension = Path.GetExtension(file).ToLowerInvariant();
        return extension switch
        {
            ".json" => ApplyJson(file, existing, patch),
            ".ini" or ".cfg" => ApplyIni(file, existing, patch),
            ".xml" => ApplyXml(file, existing, patch),
            _ => throw new PackageException(
                $"Patch target '{file}' must be .json, .ini, .cfg or .xml."),
        };
    }

    private static string ApplyJson(string file, string? existing, TextPatch patch)
    {
        JsonObject root;
        if (string.IsNullOrWhiteSpace(existing))
        {
            root = new JsonObject();
        }
        else
        {
            try
            {
                root = JsonNode.Parse(existing, null, new JsonDocumentOptions
                {
                    MaxDepth = MaxDepth,
                    AllowTrailingCommas = true,
                    CommentHandling = JsonCommentHandling.Skip,
                }) as JsonObject
                    ?? throw new PackageException($"The existing {file} is not a JSON object.");
            }
            catch (JsonException)
            {
                throw new PackageException($"The existing {file} is not valid JSON, so it was not patched.");
            }
        }

        foreach (var pair in patch.Set)
        {
            SetJsonPath(file, root, pair.Key, pair.Value);
        }

        return root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + Environment.NewLine;
    }

    private static void SetJsonPath(string file, JsonObject root, string key, JsonNode? value)
    {
        string[] parts = key.Split('.', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0)
        {
            throw new PackageException($"The patch key '{key}' in {file} is not a valid path.");
        }

        JsonObject current = root;
        for (int index = 0; index < parts.Length - 1; index++)
        {
            if (current[parts[index]] is not JsonObject next)
            {
                if (current[parts[index]] is not null)
                {
                    throw new PackageException(
                        $"The patch path '{key}' in {file} crosses a value at '{parts[index]}'.");
                }

                next = new JsonObject();
                current[parts[index]] = next;
            }

            current = next;
        }

        current[parts[^1]] = value?.DeepClone();
    }

    private static string ApplyIni(string file, string? existing, TextPatch patch)
    {
        var lines = (existing ?? "").Replace("\r\n", "\n").Split('\n').ToList();
        foreach (var pair in patch.Set)
        {
            string key = pair.Key;
            string section = "";
            string name = key;
            int dot = key.LastIndexOf('.');
            if (dot > 0)
            {
                section = key[..dot].Trim();
                name = key[(dot + 1)..].Trim();
            }

            if (name.Length == 0)
            {
                throw new PackageException($"The patch key '{key}' in {file} has no setting name.");
            }

            SetIniValue(lines, section, name, Scalar(pair.Value));
        }

        return string.Join("\n", lines).TrimEnd('\n') + "\n";
    }

    private static void SetIniValue(List<string> lines, string section, string name, string value)
    {
        string current = "";
        bool inTargetSection = section.Length == 0;
        int insertAt = -1;
        for (int index = 0; index < lines.Count; index++)
        {
            string trimmed = lines[index].Trim();
            if (trimmed.StartsWith('[') && trimmed.EndsWith(']'))
            {
                current = trimmed[1..^1].Trim();
                inTargetSection = string.Equals(current, section, StringComparison.OrdinalIgnoreCase);
                if (inTargetSection)
                {
                    insertAt = index + 1;
                }

                continue;
            }

            if (!inTargetSection || trimmed.Length == 0 || trimmed.StartsWith(';') || trimmed.StartsWith('#'))
            {
                continue;
            }

            int equals = trimmed.IndexOf('=');
            string existingName = (equals > 0 ? trimmed[..equals] : trimmed).Trim();
            if (equals > 0 && string.Equals(existingName, name, StringComparison.OrdinalIgnoreCase))
            {
                lines[index] = $"{name}={value}";
                return;
            }

            insertAt = index + 1;
        }

        string line = $"{name}={value}";
        if (insertAt >= 0)
        {
            lines.Insert(insertAt, line);
            return;
        }

        if (section.Length > 0)
        {
            if (lines.Count > 0 && lines[^1].Trim().Length > 0)
            {
                lines.Add("");
            }

            lines.Add($"[{section}]");
        }

        lines.Add(line);
    }

    private static string ApplyXml(string file, string? existing, TextPatch patch)
    {
        if (string.IsNullOrWhiteSpace(existing))
        {
            throw new PackageException(
                $"The patch for {file} needs an existing XML file; a new document is not invented.");
        }

        XDocument document;
        try
        {
            var settings = new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                MaxCharactersInDocument = MaxBytes,
                IgnoreComments = false,
                IgnoreWhitespace = false,
            };
            using var reader = XmlReader.Create(new StringReader(existing), settings);
            document = XDocument.Load(reader);
        }
        catch (XmlException)
        {
            throw new PackageException($"The existing {file} is not valid XML, so it was not patched.");
        }

        foreach (var pair in patch.Set)
        {
            XElement? element = ResolveXml(document, pair.Key);
            if (element is null)
            {
                throw new PackageException($"The XML patch target '{pair.Key}' was not found in {file}.");
            }

            if (element.HasElements)
            {
                throw new PackageException(
                    $"The XML patch target '{pair.Key}' in {file} contains child elements.");
            }

            element.Value = Scalar(pair.Value);
        }

        return document.ToString() + Environment.NewLine;
    }

    private static XElement? ResolveXml(XDocument document, string key)
    {
        string[] parts = key.Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0 || document.Root is null)
        {
            return null;
        }

        XElement? current = document.Root;
        int start = string.Equals(current.Name.LocalName, parts[0], StringComparison.OrdinalIgnoreCase)
            ? 1
            : 0;
        for (int index = start; index < parts.Length && current is not null; index++)
        {
            current = current.Elements().FirstOrDefault(element =>
                string.Equals(element.Name.LocalName, parts[index], StringComparison.OrdinalIgnoreCase));
        }

        return current;
    }

    /// <summary>Inert text for a JSON scalar: strings stay unquoted, literals keep their spelling.</summary>
    private static string Scalar(JsonNode? value)
    {
        if (value is null)
        {
            return "";
        }

        if (value is JsonValue scalar && scalar.TryGetValue<string>(out string? text))
        {
            return text ?? "";
        }

        return value.ToJsonString();
    }
}
