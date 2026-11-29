using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;

namespace ViModManager.Core;

public sealed record ModBuildFile(string SourcePath, string Destination);

/// <summary>Everything the mod maker needs to produce a standard package.</summary>
public sealed class ModBuildRequest
{
    public string Name { get; init; } = "";
    public string Version { get; init; } = "1.0.0";
    public string Author { get; init; } = "";
    public string Description { get; init; } = "";

    /// <summary>Optional relative path inside the target folder for generated JSON values.</summary>
    public string? ConfigDestination { get; init; }

    public IReadOnlyList<ModBuildFile> Files { get; init; } = Array.Empty<ModBuildFile>();
}

public sealed record ModBuildResult(string PackagePath, string Id, int FileCount);

/// <summary>Live byte progress so callers can show a real bar instead of a dead window.</summary>
public sealed record ModBuildProgress(string FileName, int FileIndex, int FileCount, long BytesDone, long BytesTotal);

/// <summary>
/// Turns user-supplied files into a regular ZIP package with a <c>vmm-manifest.json</c>.
/// The result is indistinguishable from any other package: paths are validated, payloads are
/// stored as opaque bytes, and nothing is executed.
/// </summary>
public static class ModBuilder
{
    /// <summary>
    /// Files at or above this size are stored instead of deflated. Large game archives are already
    /// compressed, so deflating them again costs minutes of CPU for almost no size win.
    /// </summary>
    public const long StoreThresholdBytes = 16L * 1024 * 1024;

    private const int BufferSize = 1024 * 1024;
    private const long ReportStepBytes = 64L * 1024 * 1024;

    public static ModBuildResult Build(
        ModBuildRequest request,
        string outputDirectory,
        IProgress<ModBuildProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        string name = (request.Name ?? "").Trim();
        if (name.Length == 0)
        {
            throw new PackageException("Give the mod a name before building it.");
        }

        if (request.Files.Count == 0)
        {
            throw new PackageException("Add at least one file to the mod.");
        }

        if (name.Length > 80)
        {
            name = name[..80].Trim();
        }

        string version = string.IsNullOrWhiteSpace(request.Version) ? "1.0.0" : request.Version.Trim();
        string author = string.IsNullOrWhiteSpace(request.Author) ? "Unknown" : request.Author.Trim();
        string description = string.IsNullOrWhiteSpace(request.Description)
            ? "Created with the VI Mod Manager mod maker."
            : request.Description.Trim();
        string id = Slug(name);

        var payload = new List<(string Source, string Entry, string Destination, long Length)>();
        var mappings = new List<PackageFile>();
        foreach (ModBuildFile file in request.Files)
        {
            string source;
            try
            {
                source = Path.GetFullPath(file.SourcePath);
            }
            catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
            {
                throw new PackageException($"That file path is not valid: {file.SourcePath}");
            }

            if (!File.Exists(source))
            {
                throw new PackageException($"File not found: {file.SourcePath}");
            }

            if ((File.GetAttributes(source) & FileAttributes.ReparsePoint) != 0)
            {
                throw new PackageException($"Symbolic links and shortcuts cannot be packaged: {file.SourcePath}");
            }

            string destination = Paths.SafeRelative(file.Destination);
            string entry = $"payload/{payload.Count + 1:D2}-{EntryName(Path.GetFileName(source))}";
            payload.Add((source, entry, destination, new FileInfo(source).Length));
            mappings.Add(new PackageFile(entry, destination));
        }

        string? config = string.IsNullOrWhiteSpace(request.ConfigDestination)
            ? null
            : Paths.SafeRelative(request.ConfigDestination);
        Packages.ValidateDestinations(mappings, config);

        var manifest = new JsonObject
        {
            ["id"] = id,
            ["name"] = name,
            ["version"] = version,
            ["author"] = author,
            ["description"] = description,
            ["kind"] = ModClassifier.Classify(mappings.Select(mapping => mapping.Destination)),
        };

        var fileArray = new JsonArray();
        foreach (PackageFile mapping in mappings)
        {
            fileArray.Add(new JsonObject
            {
                ["source"] = mapping.Source,
                ["destination"] = mapping.Destination,
            });
        }

        manifest["files"] = fileArray;
        if (config is not null)
        {
            manifest["config"] = new JsonObject { ["file"] = config };
        }

        Directory.CreateDirectory(outputDirectory);
        string stem = $"{id}-{FilePart(version)}";
        string packagePath = UniquePath(outputDirectory, stem);
        string temporary = packagePath + ".part";
        long totalBytes = payload.Sum(item => item.Length);
        long doneBytes = 0;
        try
        {
            using (var archive = ZipFile.Open(temporary, ZipArchiveMode.Create))
            {
                using (var writer = new StreamWriter(
                           archive.CreateEntry(Packages.ManifestFileName, CompressionLevel.Optimal).Open(),
                           new UTF8Encoding(false)))
                {
                    writer.Write(manifest.ToJsonString(new System.Text.Json.JsonSerializerOptions
                    {
                        WriteIndented = true,
                    }));
                }

                for (int index = 0; index < payload.Count; index++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var (source, entry, _, length) = payload[index];
                    string fileName = Path.GetFileName(source);
                    CompressionLevel level = length >= StoreThresholdBytes
                        ? CompressionLevel.NoCompression
                        : CompressionLevel.Optimal;

                    progress?.Report(new ModBuildProgress(fileName, index + 1, payload.Count, doneBytes, totalBytes));

                    ZipArchiveEntry archiveEntry = archive.CreateEntry(entry, level);
                    using var input = new FileStream(
                        source, FileMode.Open, FileAccess.Read, FileShare.Read, BufferSize, FileOptions.SequentialScan);
                    using var output = archiveEntry.Open();
                    var buffer = new byte[BufferSize];
                    long reported = doneBytes;
                    int read;
                    while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        output.Write(buffer, 0, read);
                        doneBytes += read;
                        if (doneBytes - reported >= ReportStepBytes)
                        {
                            reported = doneBytes;
                            progress?.Report(new ModBuildProgress(
                                fileName, index + 1, payload.Count, doneBytes, totalBytes));
                        }
                    }

                    progress?.Report(new ModBuildProgress(fileName, index + 1, payload.Count, doneBytes, totalBytes));
                }
            }

            // Inspection reads only the central directory, so this stays fast even for huge payloads.
            PackageContents check = Packages.Inspect(temporary);
            if (check.Manifest is null)
            {
                throw new PackageException("The built package is missing its manifest.");
            }

            File.Move(temporary, packagePath);
            return new ModBuildResult(packagePath, id, payload.Count);
        }
        catch
        {
            TryDelete(temporary);
            throw;
        }
    }

    /// <summary>Stable package identifier suggestion for a display name.</summary>
    public static string SuggestId(string name) => Slug(name ?? "");

    private static string Slug(string value)
    {
        var builder = new StringBuilder();
        foreach (char character in value.ToLowerInvariant())
        {
            if (char.IsLetterOrDigit(character))
            {
                builder.Append(character);
            }
            else if (builder.Length > 0 && builder[^1] != '-')
            {
                builder.Append('-');
            }
        }

        string slug = builder.ToString().Trim('-');
        if (slug.Length == 0)
        {
            slug = "custom-mod";
        }

        return slug.Length > 48 ? slug[..48].Trim('-') : slug;
    }

    private static string EntryName(string fileName)
    {
        string safe = FilePart(fileName);
        return safe.Length == 0 ? "file.bin" : safe;
    }

    private static string FilePart(string value)
    {
        var builder = new StringBuilder();
        foreach (char character in value)
        {
            builder.Append(character is '<' or '>' or ':' or '"' or '/' or '\\' or '|' or '?' or '*'
                || char.IsControl(character)
                ? '-'
                : character);
        }

        string text = builder.ToString().Trim(' ', '.');
        return text.Length == 0 ? "1.0.0" : text;
    }

    private static string UniquePath(string directory, string stem)
    {
        string path = Path.Combine(directory, stem + ".zip");
        int suffix = 2;
        while (File.Exists(path))
        {
            path = Path.Combine(directory, $"{stem}-{suffix}.zip");
            suffix++;
        }

        return path;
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
            // A leftover .part file is harmless; the next build uses a different name.
        }
    }
}
