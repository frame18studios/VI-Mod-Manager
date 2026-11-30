using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;

namespace ViModManager.Core;

/// <summary>One optional set of file mappings in a manifest. Groups are alternatives chosen by the user.</summary>
public sealed record FileGroup(
    string Id,
    string Label,
    string Description,
    bool DefaultSelected,
    IReadOnlyList<PackageFile> Files,
    string GroupKey = "",
    string Selection = "Any",
    IReadOnlyList<FomodFlag>? Flags = null,
    IReadOnlyList<FomodFlag>? FlagDependencies = null);

/// <summary>
/// Reads optional <c>file_groups</c> from a manifest. The base <c>files</c> list is always deployed;
/// selected groups add their own mappings. IDs are stable tokens, never paths.
/// </summary>
public static class ConditionalFiles
{
    public const int MaxGroups = 32;
    public const int MaxFilesPerGroup = 200;
    private const int MaxText = 120;

    public static IReadOnlyList<FileGroup> Parse(JsonObject? manifest)
    {
        var groups = new List<FileGroup>();
        if (manifest?["file_groups"] is not JsonArray array)
        {
            return groups;
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (JsonNode? node in array.Take(MaxGroups))
        {
            if (node is not JsonObject group)
            {
                throw new PackageException("Each file_groups entry must be an object.");
            }

            string id = Token(group["id"] ?? group["key"]);
            if (id.Length == 0 || !seen.Add(id))
            {
                throw new PackageException($"file_groups needs a unique id; got '{id}'.");
            }

            var files = new List<PackageFile>();
            if (group["files"] is not JsonArray fileArray)
            {
                throw new PackageException($"File group '{id}' needs a files array.");
            }

            foreach (JsonNode? item in fileArray.Take(MaxFilesPerGroup))
            {
                if (item is not JsonObject file)
                {
                    throw new PackageException($"File group '{id}' has an invalid files entry.");
                }

                string source = Text(file["source"], MaxText * 8);
                string destination = Text(file["destination"], MaxText * 8);
                if (source.Length == 0 || destination.Length == 0)
                {
                    throw new PackageException($"File group '{id}' has a mapping without a source and destination.");
                }

                files.Add(new PackageFile(Paths.SafeRelative(source), Paths.SafeRelative(destination)));
            }

            if (files.Count == 0)
            {
                throw new PackageException($"File group '{id}' has no files.");
            }

            groups.Add(new FileGroup(
                id,
                Text(group["label"] ?? group["name"], MaxText) is string label && label.Length > 0 ? label : id,
                Text(group["description"], MaxText * 4),
                group["default"] is JsonValue value && value.GetValueKind() == System.Text.Json.JsonValueKind.True,
                files));
        }

        return groups;
    }

    public static IReadOnlyList<string> DefaultSelection(JsonObject? manifest) =>
        Parse(manifest).Where(group => group.DefaultSelected).Select(group => group.Id).ToList();

    /// <summary>Base files plus the mappings from selected groups, with one shared collision check.</summary>
    public static List<PackageFile> Files(JsonObject manifest, IReadOnlyCollection<string>? selectedIds)
    {
        var files = Packages.Files(manifest);
        var groups = Parse(manifest);
        if (groups.Count == 0)
        {
            return files;
        }

        var selected = selectedIds is null
            ? new HashSet<string>(DefaultSelection(manifest), StringComparer.OrdinalIgnoreCase)
            : new HashSet<string>(selectedIds.Where(id => !string.IsNullOrWhiteSpace(id)), StringComparer.OrdinalIgnoreCase);
        foreach (var group in groups.Where(group => selected.Contains(group.Id)))
        {
            files.AddRange(group.Files);
        }

        Packages.ValidateDestinations(files, ModConfig.ConfigDestination(manifest));
        return files;
    }

    /// <summary>Read-only checks for the linter. Alternate groups may share destinations; simultaneous defaults may not.</summary>
    public static IReadOnlyList<string> Validate(JsonObject? manifest)
    {
        var issues = new List<string>();
        var groups = Parse(manifest);
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var group in groups)
        {
            if (!ids.Add(group.Id))
            {
                issues.Add($"Duplicate file group id: {group.Id}");
            }

            try
            {
                Packages.ValidateDestinations(group.Files);
            }
            catch (PackageException exception)
            {
                issues.Add($"File group '{group.Id}': {exception.Message}");
            }
        }

        try
        {
            Files(manifest!, groups.Where(group => group.DefaultSelected).Select(group => group.Id).ToList());
        }
        catch (PackageException exception)
        {
            issues.Add(exception.Message);
        }

        return issues;
    }

    private static string Token(JsonNode? node)
    {
        string text = Text(node, MaxText);
        return text.Length == 0 || text.Contains('/') || text.Contains('\\')
            || text.Contains("..", StringComparison.Ordinal)
            ? ""
            : text;
    }

    private static string Text(JsonNode? node, int max) => node switch
    {
        JsonValue value when value.GetValueKind() == System.Text.Json.JsonValueKind.String =>
            new string((value.GetValue<string>() ?? "").Where(character => !char.IsControl(character)).Take(max).ToArray()).Trim(),
        _ => "",
    };
}
