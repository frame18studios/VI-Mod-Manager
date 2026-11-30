using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;

namespace ViModManager.Core;

/// <summary>Streaming progress while a FOMOD package is rewritten as a manifest package.</summary>
public sealed record FomodConvertProgress(string Entry, int Index, int Total, long BytesDone, long BytesTotal);

/// <summary>Result of converting a FOMOD-only package into a standard manifest package.</summary>
public sealed record FomodConvertResult(
    string PackagePath,
    string Id,
    string Name,
    int FileCount,
    int GroupCount,
    IReadOnlyList<string> Notes);

/// <summary>
/// Rewrites a package that ships a plain-XML <c>fomod/ModuleConfig.xml</c> into a standard ZIP
/// whose <c>vmm-manifest.json</c> carries the declared file/folder mappings as <c>file_groups</c>.
/// The conversion is data-only: payload entries stream across as opaque bytes, the whole
/// <c>fomod/</c> folder is dropped, and no script, flag or dependency condition is ever executed
/// or resolved.
/// </summary>
public static class FomodConverter
{
    private const int BufferSize = 1024 * 1024;
    private const long ReportStepBytes = 64L * 1024 * 1024;
    private const int MaxLabel = 120;
    private const int MaxDescription = 480;

    public static FomodConvertResult Convert(
        string sourcePackagePath,
        string outputPath,
        IProgress<FomodConvertProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        if (!File.Exists(sourcePackagePath))
        {
            throw new PackageException("The source package is missing.");
        }

        string outputFull = Path.GetFullPath(outputPath);
        string? outputDirectory = Path.GetDirectoryName(outputFull);
        if (string.IsNullOrEmpty(outputDirectory))
        {
            throw new PackageException("Choose a folder for the converted package.");
        }

        FomodPackage fomod = FomodParser.ReadPackage(sourcePackagePath);
        if (fomod.Module is null)
        {
            throw new PackageException(
                "This package has no readable fomod/ModuleConfig.xml, so there is nothing to convert.");
        }

        FomodChoicePlan plan = FomodChoices.Build(fomod.Module, fomod.Entries);
        var notes = new List<string>(plan.Notes);

        // Plan sources use the wrapper-stripped keys; the output archive keeps the original entry
        // names, so translate each mapping back to its raw spelling before writing the manifest.
        var rawByKey = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (KeyValuePair<string, string> pair in Packages.EntrySourceMap(fomod.Entries))
        {
            rawByKey[pair.Key] = Normalize(pair.Value);
        }

        string stem = Path.GetFileNameWithoutExtension(sourcePackagePath);
        string name = fomod.Module.Name.Length > 0 ? fomod.Module.Name : stem;
        string id = ModBuilder.SuggestId(name);
        string author = fomod.Module.Author.Length > 0 ? fomod.Module.Author : "Unknown";
        string description = fomod.Module.Description.Length > 0
            ? fomod.Module.Description
            : "Converted from a FOMOD declaration; installer scripts and conditions were not run.";

        var manifest = new JsonObject
        {
            ["id"] = id,
            ["name"] = Clean(name, 120),
            ["version"] = "1.0.0",
            ["author"] = Clean(author, 120),
            ["description"] = Clean(description, 480),
        };

        var filesArray = new JsonArray();
        var allDestinations = new List<string>();
        foreach (PackageFile file in plan.BaseFiles)
        {
            filesArray.Add(Mapping(file, rawByKey));
            allDestinations.Add(file.Destination);
        }

        manifest["files"] = filesArray;

        var groupsArray = new JsonArray();
        int groupCount = 0;
        foreach (FileGroup group in plan.Groups)
        {
            if (groupCount >= ConditionalFiles.MaxGroups)
            {
                notes.Add($"Only the first {ConditionalFiles.MaxGroups} options were converted.");
                break;
            }

            if (group.Files.Count > ConditionalFiles.MaxFilesPerGroup)
            {
                notes.Add($"Option '{group.Label}' was skipped: it declares more than " +
                          $"{ConditionalFiles.MaxFilesPerGroup} files.");
                continue;
            }

            if (!IsSafeToken(group.Id))
            {
                notes.Add($"Option '{group.Label}' was skipped: its id is not a safe token.");
                continue;
            }

            var groupFiles = new JsonArray();
            foreach (PackageFile file in group.Files)
            {
                groupFiles.Add(Mapping(file, rawByKey));
                allDestinations.Add(file.Destination);
            }

            groupsArray.Add(new JsonObject
            {
                ["id"] = group.Id,
                ["label"] = Clean(group.Label, MaxLabel),
                ["description"] = Clean(group.Description, MaxDescription),
                ["default"] = false,
                ["files"] = groupFiles,
            });
            groupCount++;
        }

        if (groupsArray.Count > 0)
        {
            manifest["file_groups"] = groupsArray;
        }

        manifest["kind"] = ModClassifier.Classify(allDestinations);

        try
        {
            IReadOnlyList<string> issues = ConditionalFiles.Validate(manifest);
            if (issues.Count > 0)
            {
                throw new PackageException(
                    "The converted manifest failed validation: " + string.Join(" ", issues));
            }

            _ = Packages.Files(manifest);
        }
        catch (PackageException exception) when (exception.Message.StartsWith("The converted manifest", StringComparison.Ordinal))
        {
            throw;
        }
        catch (PackageException exception)
        {
            throw new PackageException("The converted manifest is not valid: " + exception.Message);
        }

        // Every manifest source must exist in the output archive.
        var requiredSources = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (JsonNode? node in filesArray.Concat(groupsArray.OfType<JsonObject>()
                     .SelectMany(group => group["files"]!.AsArray())))
        {
            if (node is JsonObject mapping && mapping["source"] is JsonValue source)
            {
                requiredSources.Add(source.GetValue<string>());
            }
        }

        Directory.CreateDirectory(outputDirectory);
        string temporary = outputFull + ".part";
        try
        {
            using ZipArchive source = Packages.OpenArchive(sourcePackagePath);
            List<ZipArchiveEntry> included = source.Entries
                .Where(entry => entry.Name.Length > 0 && Include(entry))
                .ToList();
            long totalBytes = included.Sum(entry => entry.Length);

            var written = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            using (var output = ZipFile.Open(temporary, ZipArchiveMode.Create))
            {
                using (var writer = new StreamWriter(
                           output.CreateEntry(Packages.ManifestFileName, CompressionLevel.Optimal).Open(),
                           new UTF8Encoding(false)))
                {
                    writer.Write(manifest.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
                }

                long doneBytes = 0;
                int index = 0;
                foreach (ZipArchiveEntry entry in included)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    string entryName = Normalize(entry.FullName);
                    if (!written.Add(entryName))
                    {
                        notes.Add($"Duplicate archive entry '{entryName}' was copied once.");
                        continue;
                    }

                    progress?.Report(new FomodConvertProgress(
                        entryName, index + 1, included.Count, doneBytes, totalBytes));

                    CompressionLevel level = entry.Length >= ModBuilder.StoreThresholdBytes
                        ? CompressionLevel.NoCompression
                        : CompressionLevel.Optimal;
                    ZipArchiveEntry target = output.CreateEntry(entryName, level);
                    using Stream input = entry.Open();
                    using Stream outputStream = target.Open();
                    var buffer = new byte[BufferSize];
                    long reported = doneBytes;
                    int read;
                    while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        outputStream.Write(buffer, 0, read);
                        doneBytes += read;
                        if (doneBytes - reported >= ReportStepBytes)
                        {
                            reported = doneBytes;
                            progress?.Report(new FomodConvertProgress(
                                entryName, index + 1, included.Count, doneBytes, totalBytes));
                        }
                    }

                    index++;
                    progress?.Report(new FomodConvertProgress(
                        entryName, index, included.Count, doneBytes, totalBytes));
                }

                foreach (string required in requiredSources)
                {
                    if (!written.Contains(required))
                    {
                        throw new PackageException(
                            $"The converted package would be missing the declared source '{required}'.");
                    }
                }
            }

            PackageContents check = Packages.Inspect(temporary);
            if (check.Manifest is null)
            {
                throw new PackageException("The converted package is missing its manifest.");
            }

            File.Move(temporary, outputFull, true);
            return new FomodConvertResult(
                outputFull,
                id,
                name,
                written.Count,
                groupCount,
                notes);
        }
        catch
        {
            TryDelete(temporary);
            throw;
        }
    }

    private static JsonObject Mapping(PackageFile file, IReadOnlyDictionary<string, string> rawByKey)
    {
        string source = rawByKey.TryGetValue(file.Source, out string? raw) ? raw : Normalize(file.Source);
        return new JsonObject
        {
            ["source"] = source,
            ["destination"] = file.Destination,
        };
    }

    /// <summary>
    /// Payload entries travel across; the FOMOD folder (including any script.cs) and any old root
    /// manifest are installer metadata and never enter the converted package.
    /// </summary>
    private static bool Include(ZipArchiveEntry entry)
    {
        string name = Normalize(entry.FullName);
        if (IsFomodPath(name))
        {
            return false;
        }

        return !string.Equals(name, Packages.ManifestFileName, StringComparison.OrdinalIgnoreCase)
            && !string.Equals(name, Packages.LegacyManifestFileName, StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsFomodPath(string name)
    {
        string normalized = name.TrimStart('/');
        return normalized.Equals("fomod", StringComparison.OrdinalIgnoreCase)
            || normalized.StartsWith("fomod/", StringComparison.OrdinalIgnoreCase)
            || normalized.Contains("/fomod/", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsSafeToken(string value) =>
        value.Length > 0
        && !value.Contains('/')
        && !value.Contains('\\')
        && !value.Contains("..", StringComparison.Ordinal);

    private static string Normalize(string path) => path.Replace('\\', '/').Trim();

    private static string Clean(string? value, int max) =>
        new string((value ?? "").Where(character => !char.IsControl(character)).Take(max).ToArray()).Trim();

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
            // A leftover .part file is harmless; the next conversion uses a fresh name.
        }
    }
}
