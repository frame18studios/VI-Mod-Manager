using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace ViModManager.Core;

/// <summary>
/// A file-type label only. An adapter never opens a container, runs code, or launches a tool;
/// it tells the manager which extensions should be inventoried as opaque bytes.
/// </summary>
public sealed record OpaqueAdapter(
    string Id,
    string DisplayName,
    IReadOnlyList<string> Extensions,
    string Note,
    string Source);

/// <summary>Loaded data-only adapter descriptors plus any descriptors that were refused.</summary>
public sealed record OpaqueAdapterCatalog(
    IReadOnlyList<OpaqueAdapter> Adapters,
    IReadOnlyList<string> Errors);

/// <summary>One whole file found in the selected target folder.</summary>
public sealed record OpaqueContainerEntry(
    string RelativePath,
    string Name,
    string Extension,
    long Bytes,
    string AdapterId,
    string AdapterName);

/// <summary>Read-only inventory of opaque files in a user-selected folder.</summary>
public sealed record OpaqueContainerScan(
    string Path,
    IReadOnlyList<OpaqueAdapter> Adapters,
    IReadOnlyList<OpaqueContainerEntry> Files,
    IReadOnlyList<string> Errors,
    string Message);

/// <summary>
/// Asset-free handoff document. It carries names, sizes and paths — never container bytes,
/// keys, payloads or instructions for another program to execute.
/// </summary>
public sealed class OpaqueContainerManifest
{
    public int Version { get; set; } = 1;
    public string Tool { get; set; } = "VI Mod Manager";
    public string Note { get; set; } = "Inventory only: no container bytes, keys or payloads.";
    public string CreatedAt { get; set; } = "";
    public string Root { get; set; } = "";
    public List<OpaqueAdapter> Adapters { get; set; } = new();
    public List<OpaqueContainerEntry> Files { get; set; } = new();
    public List<string> Warnings { get; set; } = new();
}

/// <summary>
/// Declarative, opt-in interoperability for whole-file payloads. Built-in RPF rules and
/// user-supplied <c>*.vmmadapter.json</c> descriptors only classify file names. Descriptors are
/// parsed as bounded JSON with a fixed field set; no DLLs, scripts, commands, paths to tools,
/// network calls or proprietary container access are supported.
/// </summary>
public static class OpaqueContainers
{
    public const string DescriptorPattern = "*.vmmadapter.json";
    public const string ManifestExtension = ".json";
    public const int CurrentManifestVersion = 1;

    private const int MaxDescriptorBytes = 64 * 1024;
    private const int MaxFiles = 20_000;
    private const int MaxExtensions = 16;
    private const int MaxId = 64;
    private const int MaxText = 120;
    private const int MaxNote = 240;

    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    private static readonly HashSet<string> AllowedFields = new(StringComparer.OrdinalIgnoreCase)
    {
        "id", "name", "extensions", "note",
    };

    private static readonly OpaqueAdapter[] BuiltInAdapters =
    {
        new(
            "rpf-container",
            "RPF / RPF9 container",
            new[] { ".rpf", ".rpf9" },
            "Whole file only. This manager does not list, decrypt or rebuild the container.",
            "built-in"),
    };

    public static IReadOnlyList<OpaqueAdapter> BuiltIn => BuiltInAdapters;

    /// <summary>Loads built-in rules and bounded, data-only descriptors from one directory.</summary>
    public static OpaqueAdapterCatalog LoadAdapters(string? directory)
    {
        var adapters = new List<OpaqueAdapter>(BuiltInAdapters);
        var errors = new List<string>();
        if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
        {
            return new OpaqueAdapterCatalog(adapters, errors);
        }

        List<string> files;
        try
        {
            files = Directory
                .EnumerateFiles(directory, DescriptorPattern, SearchOption.TopDirectoryOnly)
                .OrderBy(file => file, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            errors.Add("The adapters folder could not be read; built-in rules only were loaded.");
            return new OpaqueAdapterCatalog(adapters, errors);
        }

        var ids = new HashSet<string>(adapters.Select(adapter => adapter.Id), StringComparer.OrdinalIgnoreCase);
        var extensions = new HashSet<string>(
            adapters.SelectMany(adapter => adapter.Extensions),
            StringComparer.OrdinalIgnoreCase);

        foreach (string file in files)
        {
            try
            {
                OpaqueAdapter adapter = ParseDescriptor(file);
                if (!ids.Add(adapter.Id))
                {
                    throw new PackageException($"duplicate adapter id '{adapter.Id}'");
                }

                foreach (string extension in adapter.Extensions)
                {
                    if (!extensions.Add(extension))
                    {
                        throw new PackageException($"extension '{extension}' is already registered");
                    }
                }

                adapters.Add(adapter);
            }
            catch (Exception exception) when (exception is PackageException or JsonException
                or IOException or UnauthorizedAccessException)
            {
                errors.Add($"{Path.GetFileName(file)}: {exception.Message}");
            }
        }

        return new OpaqueAdapterCatalog(adapters, errors);
    }

    /// <summary>Walks the selected folder by name and size only; file contents are never opened.</summary>
    public static OpaqueContainerScan Scan(string? folder, string? adapterDirectory = null)
    {
        OpaqueAdapterCatalog catalog = LoadAdapters(adapterDirectory);
        var errors = catalog.Errors.ToList();
        string? root = TryRoot(folder);
        if (root is null)
        {
            return new OpaqueContainerScan("", catalog.Adapters, Array.Empty<OpaqueContainerEntry>(),
                errors, "Choose an existing target folder first.");
        }

        var byExtension = new Dictionary<string, OpaqueAdapter>(StringComparer.OrdinalIgnoreCase);
        foreach (OpaqueAdapter adapter in catalog.Adapters)
        {
            foreach (string extension in adapter.Extensions)
            {
                byExtension[extension] = adapter;
            }
        }

        var files = new List<OpaqueContainerEntry>();
        bool truncated = false;
        try
        {
            Walk(root, root, byExtension, files, () => truncated = true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            errors.Add("Part of the folder was unreadable; the inventory may be incomplete.");
        }

        files = files.OrderBy(file => file.RelativePath, StringComparer.OrdinalIgnoreCase).ToList();
        long bytes = files.Sum(file => file.Bytes);
        string message = files.Count == 0
            ? "No registered opaque containers found in this folder."
            : $"{files.Count} registered opaque container(s) · {bytes:N0} byte(s) · inventory only"
              + (truncated ? " · scan stopped after 20,000 files" : "");
        if (errors.Count > 0)
        {
            message += $" · {errors.Count} descriptor(s)/scan issue(s)";
        }

        return new OpaqueContainerScan(root, catalog.Adapters, files, errors, message);
    }

    /// <summary>Writes a metadata-only inventory to a path the user chose.</summary>
    public static string Export(string path, OpaqueContainerScan scan)
    {
        if (scan.Path.Length == 0)
        {
            throw new PackageException("Scan a target folder before exporting an inventory.");
        }

        if (!string.Equals(Path.GetExtension(path), ManifestExtension, StringComparison.OrdinalIgnoreCase))
        {
            throw new PackageException($"An opaque container inventory must end in {ManifestExtension}.");
        }

        string full = Path.GetFullPath(path);
        string? directory = Path.GetDirectoryName(full);
        if (directory is null)
        {
            throw new PackageException("The inventory path is incomplete.");
        }

        var manifest = new OpaqueContainerManifest
        {
            Version = CurrentManifestVersion,
            CreatedAt = DateTimeOffset.UtcNow.ToString("O"),
            Root = scan.Path,
        };
        manifest.Adapters.AddRange(scan.Adapters);
        manifest.Files.AddRange(scan.Files);
        manifest.Warnings.AddRange(scan.Errors);

        Directory.CreateDirectory(directory);
        string temporary = Path.Combine(
            directory, $".{Path.GetFileName(full)}-{Guid.NewGuid():N}.tmp");
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var writer = new StreamWriter(stream))
            {
                writer.Write(JsonSerializer.Serialize(manifest, Options));
            }

            File.Move(temporary, full, true);
        }
        finally
        {
            TryDelete(temporary);
        }

        return full;
    }

    private static OpaqueAdapter ParseDescriptor(string file)
    {
        if (new FileInfo(file).Length > MaxDescriptorBytes)
        {
            throw new PackageException("the descriptor is too large to be a data-only file");
        }

        JsonObject? document;
        try
        {
            document = JsonNode.Parse(File.ReadAllText(file)) as JsonObject;
        }
        catch (JsonException exception)
        {
            throw new PackageException($"invalid JSON: {exception.Message}");
        }

        if (document is null)
        {
            throw new PackageException("the descriptor must be a JSON object");
        }

        foreach (string field in document.Select(property => property.Key))
        {
            if (!AllowedFields.Contains(field))
            {
                throw new PackageException(
                    $"unsupported field '{field}'; adapters are data only and cannot run commands");
            }
        }

        string id = Token(document["id"], "id", MaxId);
        string name = Clean(document["name"], MaxText);
        if (name.Length == 0)
        {
            throw new PackageException("name is required");
        }

        if (document["extensions"] is not JsonArray array || array.Count == 0 || array.Count > MaxExtensions)
        {
            throw new PackageException($"extensions must list 1 to {MaxExtensions} file extensions");
        }

        var extensions = new List<string>();
        foreach (JsonNode? item in array)
        {
            string extension = Clean(item, 16).ToLowerInvariant();
            if (extension.Length < 2 || extension[0] != '.'
                || extension.Skip(1).Any(character => !char.IsAsciiLetterOrDigit(character) && character != '_'))
            {
                throw new PackageException($"'{extension}' is not a safe file extension");
            }

            if (!extensions.Contains(extension, StringComparer.OrdinalIgnoreCase))
            {
                extensions.Add(extension);
            }
        }

        string note = Clean(document["note"], MaxNote);
        if (note.Length == 0)
        {
            note = "Registered as an opaque payload; no parsing is performed.";
        }

        return new OpaqueAdapter(id, name, extensions, note, Path.GetFileName(file));
    }

    private static string Token(JsonNode? node, string label, int max)
    {
        string value = Clean(node, max);
        if (value.Length == 0
            || value.Any(character => !char.IsAsciiLetterOrDigit(character) && character != '_' && character != '-'))
        {
            throw new PackageException($"{label} must be a short token of letters, digits, '_' or '-'");
        }

        return value;
    }

    private static string Clean(JsonNode? node, int max)
    {
        if (node is not JsonValue value)
        {
            return "";
        }

        string text;
        try
        {
            text = value.GetValue<string>();
        }
        catch (InvalidOperationException)
        {
            return "";
        }

        text = text.Replace('\r', ' ').Replace('\n', ' ').Trim();
        return text.Length <= max
            ? text
            : throw new PackageException($"a descriptor field is longer than {max} characters");
    }

    private static string? TryRoot(string? folder)
    {
        if (string.IsNullOrWhiteSpace(folder))
        {
            return null;
        }

        try
        {
            string root = Path.GetFullPath(folder);
            return Directory.Exists(root) ? root : null;
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException
            or PathTooLongException)
        {
            return null;
        }
    }

    private static void Walk(
        string root,
        string directory,
        IReadOnlyDictionary<string, OpaqueAdapter> byExtension,
        List<OpaqueContainerEntry> files,
        Action onLimit)
    {
        if (files.Count >= MaxFiles)
        {
            onLimit();
            return;
        }

        foreach (string file in Directory.EnumerateFiles(directory, "*", SearchOption.TopDirectoryOnly))
        {
            if (files.Count >= MaxFiles)
            {
                onLimit();
                return;
            }

            string? relative = TryRelative(root, file);
            if (relative is null || !byExtension.TryGetValue(Path.GetExtension(file), out OpaqueAdapter? adapter))
            {
                continue;
            }

            long bytes;
            try
            {
                bytes = new FileInfo(file).Length;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                bytes = 0;
            }

            files.Add(new OpaqueContainerEntry(
                relative,
                Path.GetFileName(relative),
                Path.GetExtension(file).ToLowerInvariant(),
                bytes,
                adapter.Id,
                adapter.DisplayName));
        }

        foreach (string child in Directory.EnumerateDirectories(directory, "*", SearchOption.TopDirectoryOnly))
        {
            if (Paths.IsReparsePoint(child))
            {
                continue;
            }

            Walk(root, child, byExtension, files, onLimit);
        }
    }

    private static string? TryRelative(string root, string file)
    {
        try
        {
            string relative = Path.GetRelativePath(root, file).Replace('\\', '/');
            string safe = Paths.SafeRelative(relative);
            string resolved = Paths.ResolveWithin(root, safe);
            return string.Equals(resolved, Path.GetFullPath(file), StringComparison.OrdinalIgnoreCase)
                ? safe
                : null;
        }
        catch (Exception exception) when (exception is PackageException or ArgumentException
            or NotSupportedException or PathTooLongException)
        {
            return null;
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
            // Never mask the export result with a staging cleanup failure.
        }
    }
}
