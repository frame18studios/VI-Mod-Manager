using System;
using System.Collections.Generic;
using System.Linq;

namespace ViModManager.Core;

/// <summary>
/// Declarative file groupings derived from a FOMOD module. Base files deploy unless a selected
/// option adds a mapping; the groups are alternatives chosen in the Library.
/// </summary>
public sealed record FomodChoicePlan(
    IReadOnlyList<FileGroup> Groups,
    IReadOnlyList<PackageFile> BaseFiles,
    IReadOnlyList<string> Notes,
    bool IsFomod = false)
{
    public static FomodChoicePlan Empty { get; } =
        new(Array.Empty<FileGroup>(), Array.Empty<PackageFile>(), Array.Empty<string>());

    /// <summary>True when at least one selectable option was derived.</summary>
    public bool HasChoices => Groups.Count > 0;

    /// <summary>
    /// True when the FOMOD was readable. Its declared sources are then never auto-deployed, even
    /// if every declaration failed validation.
    /// </summary>
    public bool HasDeclarations => IsFomod;
}

/// <summary>
/// Converts explicit FOMOD <c>file</c> and <c>folder</c> declarations into the same
/// <see cref="FileGroup"/> shape used by manifest variants. Only declared source/destination
/// mappings are used. Scripts, flags, dependency rules and installer selection logic are ignored;
/// every group starts unselected so the user makes the choice.
/// </summary>
public static class FomodChoices
{
    public const int MaxGroups = 64;
    public const int MaxFilesPerGroup = 500;
    private const int MaxLabel = 120;
    private const int MaxDescription = 240;
    private const int MaxNotes = 8;

    private sealed record Entry(string Key, string Raw);

    public static FomodChoicePlan Build(FomodModule module, IReadOnlyList<string> entries)
    {
        // EntrySourceMap applies the same single-wrapper stripping used by auto-deploy, while
        // keeping the raw archive spelling so FOMOD sources resolve in either form.
        var archive = Packages.EntrySourceMap(entries)
            .Select(pair => new Entry(pair.Key, pair.Value))
            .Distinct()
            .ToList();
        var groups = new List<FileGroup>();
        var notes = new List<string>();
        var declaredSources = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var requiredFiles = new List<PackageFile>();

        // Collect every declared source before the display cap is applied, so a truncated list
        // of groups can never turn an unoffered option's files into auto-deployed base files.
        foreach (FomodStep step in module.Steps)
        {
            foreach (FomodGroup group in step.Groups)
            {
                foreach (FomodOption option in group.Options)
                {
                    CollectSources(option.Files, archive, declaredSources);
                }
            }
        }

        var requiredSeen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var requiredDestinations = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (FomodFileMapping mapping in module.RequiredFiles)
        {
            CollectSources(new[] { mapping }, archive, declaredSources);
            if (!TryMap(new[] { mapping }, archive, out List<PackageFile> mapped, out string? reason))
            {
                if (notes.Count < MaxNotes)
                {
                    notes.Add($"Required FOMOD file '{mapping.Source}' was skipped: {reason}");
                }

                continue;
            }

            foreach (PackageFile file in mapped)
            {
                string key = file.Source + "\0" + file.Destination;
                if (requiredSeen.Contains(key))
                {
                    continue;
                }

                if (!requiredDestinations.Add(file.Destination))
                {
                    if (notes.Count < MaxNotes)
                    {
                        notes.Add($"Required FOMOD files collide at destination '{file.Destination}'.");
                    }

                    continue;
                }

                requiredSeen.Add(key);
                requiredFiles.Add(file);
            }
        }

        int skipped = 0;
        int recordedSkips = 0;

        for (int stepIndex = 0; stepIndex < module.Steps.Count && groups.Count < MaxGroups; stepIndex++)
        {
            FomodStep step = module.Steps[stepIndex];
            for (int groupIndex = 0; groupIndex < step.Groups.Count && groups.Count < MaxGroups; groupIndex++)
            {
                FomodGroup group = step.Groups[groupIndex];
                for (int optionIndex = 0;
                    optionIndex < group.Options.Count && groups.Count < MaxGroups;
                    optionIndex++)
                {
                    FomodOption option = group.Options[optionIndex];
                    if (option.Files.Count == 0)
                    {
                        continue;
                    }

                    if (!TryMap(option.Files, archive, out List<PackageFile> files, out string? reason))
                    {
                        skipped++;
                        if (notes.Count < MaxNotes)
                        {
                            notes.Add($"{OptionLabel(step, group, option, optionIndex)}: {reason}");
                            recordedSkips++;
                        }

                        continue;
                    }

                    if (!FileDependenciesMet(option.FileDependencies, option.DependencyType, archive))
                    {
                        skipped++;
                        if (notes.Count < MaxNotes)
                        {
                            notes.Add(
                                $"{OptionLabel(step, group, option, optionIndex)}: a declared file dependency is not met.");
                            recordedSkips++;
                        }

                        continue;
                    }

                    string id = $"fomod-s{stepIndex + 1}-g{groupIndex + 1}-o{optionIndex + 1}";
                    groups.Add(new FileGroup(
                        id,
                        CleanLabel(OptionLabel(step, group, option, optionIndex)),
                        CleanDescription(option.Description),
                        false,
                        files,
                        $"fomod-s{stepIndex + 1}-g{groupIndex + 1}",
                        group.Selection,
                        option.Flags,
                        option.FlagDependencies));
                }
            }
        }

        if (skipped > recordedSkips)
        {
            notes.Add($"{skipped - recordedSkips} more FOMOD option declaration(s) were skipped.");
        }

        int declaredOptions = module.Steps.Sum(step =>
            step.Groups.Sum(group => group.Options.Count(option => option.Files.Count > 0)));
        if (declaredOptions > MaxGroups)
        {
            notes.Add($"Only the first {MaxGroups} FOMOD options with file mappings are offered.");
        }

        CollectSources(module.ConditionalFiles, archive, declaredSources);
        if (module.ConditionalFiles.Count > 0)
        {
            notes.Add("Conditional FOMOD file entries are not evaluated and are not deployed automatically.");
        }

        var claimedDestinations = groups
            .SelectMany(group => group.Files)
            .Concat(requiredFiles)
            .Select(file => file.Destination)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var baseFiles = new List<PackageFile>(requiredFiles);
        var baseDestinations = requiredFiles
            .Select(file => file.Destination)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (Entry entry in archive)
        {
            if (IsFomodMetadata(entry.Key) || IsFomodMetadata(entry.Raw))
            {
                continue;
            }

            // Every source named by the FOMOD is choice or condition payload, never an
            // always-deployed base file. A destination claimed by a mapping also stays out of
            // the base set so selecting a group cannot create an avoidable collision.
            if (declaredSources.Contains(entry.Key) || claimedDestinations.Contains(entry.Key))
            {
                continue;
            }

            if (!baseDestinations.Add(entry.Key))
            {
                continue;
            }

            baseFiles.Add(new PackageFile(entry.Key, entry.Key));
        }

        try
        {
            Packages.ValidateDestinations(baseFiles);
        }
        catch (PackageException exception)
        {
            notes.Add("Base files were not offered: " + exception.Message);
            baseFiles.Clear();
        }

        return new FomodChoicePlan(groups, baseFiles, notes, true);
    }

    /// <summary>Base files plus one selected group's mappings, with one shared collision check.</summary>
    public static List<PackageFile> Files(
        FomodChoicePlan plan,
        IReadOnlyCollection<string>? selectedIds)
    {
        var files = new List<PackageFile>(plan.BaseFiles);
        if (!plan.HasChoices)
        {
            return files;
        }

        var selected = selectedIds is null
            ? new HashSet<string>(
                plan.Groups.Where(group => group.DefaultSelected).Select(group => group.Id),
                StringComparer.OrdinalIgnoreCase)
            : new HashSet<string>(
                selectedIds.Where(id => !string.IsNullOrWhiteSpace(id)),
                StringComparer.OrdinalIgnoreCase);

        List<FileGroup> included = plan.Groups
            .Where(group => selected.Contains(group.Id)
                || group.Selection.Equals("SelectAll", StringComparison.OrdinalIgnoreCase))
            .ToList();

        // Group-type semantics: a SelectExactlyOne or SelectAtMostOne group is a real choice.
        // Selecting two of its options is refused rather than silently deploying both. A required
        // group with nothing selected deploys nothing from it, so importing stays possible.
        foreach (var bucket in included
                     .Where(group => group.GroupKey.Length > 0)
                     .GroupBy(group => group.GroupKey, StringComparer.OrdinalIgnoreCase))
        {
            int chosen = bucket.Count();
            string selection = bucket.First().Selection;
            if (chosen > 1 && selection.Equals("SelectExactlyOne", StringComparison.OrdinalIgnoreCase))
            {
                throw new PackageException(
                    $"The FOMOD group '{bucket.First().Label}' allows exactly one option; {chosen} are selected.");
            }

            if (chosen > 1 && selection.Equals("SelectAtMostOne", StringComparison.OrdinalIgnoreCase))
            {
                throw new PackageException(
                    $"The FOMOD group '{bucket.First().Label}' allows at most one option; {chosen} are selected.");
            }
        }

        var flags = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (FileGroup group in included)
        {
            foreach (FomodFlag flag in group.Flags ?? Array.Empty<FomodFlag>())
            {
                flags[flag.Name] = flag.Value;
            }
        }

        foreach (FileGroup group in included)
        {
            if (FlagDependenciesMet(group.FlagDependencies, flags))
            {
                files.AddRange(group.Files);
            }
        }

        Packages.ValidateDestinations(files);
        return files;
    }

    private static bool FlagDependenciesMet(
        IReadOnlyList<FomodFlag>? dependencies,
        IReadOnlyDictionary<string, string> flags)
    {
        if (dependencies is null || dependencies.Count == 0)
        {
            return true;
        }

        foreach (FomodFlag dependency in dependencies)
        {
            if (!flags.TryGetValue(dependency.Name, out string? value)
                || !string.Equals(value, dependency.Value, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        return true;
    }

    private static bool FileDependenciesMet(
        IReadOnlyList<FomodFileDependency> dependencies,
        string dependencyType,
        IReadOnlyList<Entry> archive)
    {
        if (dependencies.Count == 0)
        {
            return true;
        }

        bool any = dependencyType.Equals("Or", StringComparison.OrdinalIgnoreCase);
        int satisfied = 0;
        foreach (FomodFileDependency dependency in dependencies)
        {
            string normalized = NormalizeSource(dependency.File);
            bool exists = normalized.Length > 0 && archive.Any(entry =>
                string.Equals(entry.Key, normalized, StringComparison.OrdinalIgnoreCase)
                || string.Equals(NormalizeSource(entry.Raw), normalized, StringComparison.OrdinalIgnoreCase));
            bool met = dependency.Active == exists;
            if (any && met)
            {
                return true;
            }

            if (!any && !met)
            {
                return false;
            }

            if (met)
            {
                satisfied++;
            }
        }

        return any ? satisfied > 0 : true;
    }

    /// <summary>Marks every resolved source as FOMOD-owned so it is never auto-deployed as base.</summary>
    private static void CollectSources(
        IReadOnlyList<FomodFileMapping> mappings,
        IReadOnlyList<Entry> archive,
        HashSet<string> sources)
    {
        foreach (FomodFileMapping mapping in mappings)
        {
            string source = NormalizeSource(mapping.Source);
            if (source.Length == 0)
            {
                continue;
            }

            if (mapping.IsFolder)
            {
                var matches = source == "."
                    ? archive.Where(entry =>
                        !IsFomodMetadata(entry.Key) && !IsFomodMetadata(entry.Raw))
                    : archive.Where(entry => InFolder(entry, source));
                foreach (Entry entry in matches)
                {
                    sources.Add(entry.Key);
                }
            }
            else if (ResolveSource(archive, source) is Entry entry)
            {
                sources.Add(entry.Key);
            }
        }
    }

    private static bool TryMap(
        IReadOnlyList<FomodFileMapping> mappings,
        IReadOnlyList<Entry> archive,
        out List<PackageFile> files,
        out string? reason)
    {
        files = new List<PackageFile>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var destinations = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (FomodFileMapping mapping in mappings)
        {
            string source = NormalizeSource(mapping.Source);
            if (source.Length == 0)
            {
                reason = "a declaration has no source path.";
                return false;
            }

            if (mapping.IsFolder)
            {
                List<Entry> matches = source == "."
                    ? archive.Where(entry =>
                        !IsFomodMetadata(entry.Key) && !IsFomodMetadata(entry.Raw)).ToList()
                    : archive.Where(entry => InFolder(entry, source)).ToList();
                if (matches.Count == 0)
                {
                    reason = $"the folder '{mapping.Source}' was not found.";
                    return false;
                }

                foreach (Entry entry in matches)
                {
                    string relative = source == "." ? entry.Key : RelativePath(entry, source);
                    if (relative.Length == 0
                        || !TryDestination(mapping.Destination, relative, out string destination))
                    {
                        reason = $"the folder '{mapping.Source}' has an unsafe destination.";
                        return false;
                    }

                    if (!Add(files, seen, destinations, new PackageFile(entry.Key, destination)))
                    {
                        reason = $"two folder entries target destination '{destination}'.";
                        return false;
                    }

                    if (files.Count > MaxFilesPerGroup)
                    {
                        reason = $"the folder '{mapping.Source}' expands to more than "
                            + $"{MaxFilesPerGroup} files.";
                        return false;
                    }
                }
            }
            else
            {
                Entry? entry = ResolveSource(archive, source);
                if (entry is null)
                {
                    reason = $"the file '{mapping.Source}' was not found.";
                    return false;
                }

                if (!TryDestination(mapping.Destination, "", out string destination))
                {
                    reason = $"the file '{mapping.Source}' has an unsafe destination.";
                    return false;
                }

                if (!Add(files, seen, destinations, new PackageFile(entry.Key, destination)))
                {
                    reason = $"two file entries target destination '{destination}'.";
                    return false;
                }
            }
        }

        if (files.Count == 0)
        {
            reason = "no safe file mappings were found.";
            return false;
        }

        reason = null;
        return true;
    }

    private static bool Add(
        List<PackageFile> files,
        HashSet<string> seen,
        HashSet<string> destinations,
        PackageFile file)
    {
        if (!seen.Add(file.Source + "\0" + file.Destination))
        {
            return true;
        }

        if (!destinations.Add(file.Destination))
        {
            return false;
        }

        files.Add(file);
        return true;
    }

    private static Entry? ResolveSource(IReadOnlyList<Entry> archive, string source)
    {
        var raw = archive.Where(entry =>
                string.Equals(NormalizeSource(entry.Raw), source, StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (raw.Count == 1)
        {
            return raw[0];
        }

        var keyed = archive.Where(entry =>
                string.Equals(NormalizeSource(entry.Key), source, StringComparison.OrdinalIgnoreCase))
            .ToList();
        return keyed.Count == 1 ? keyed[0] : null;
    }

    private static bool InFolder(Entry entry, string source) =>
        IsUnder(entry.Raw, source) || IsUnder(entry.Key, source);

    private static bool IsUnder(string path, string folder)
    {
        string normalized = NormalizeSource(path);
        return normalized.StartsWith(folder + "/", StringComparison.OrdinalIgnoreCase);
    }

    private static string RelativePath(Entry entry, string folder)
    {
        string raw = NormalizeSource(entry.Raw);
        if (raw.StartsWith(folder + "/", StringComparison.OrdinalIgnoreCase))
        {
            return raw[(folder.Length + 1)..];
        }

        string key = NormalizeSource(entry.Key);
        return key.StartsWith(folder + "/", StringComparison.OrdinalIgnoreCase)
            ? key[(folder.Length + 1)..]
            : "";
    }

    private static bool TryDestination(string declared, string relative, out string destination)
    {
        destination = "";
        try
        {
            string basePath = (declared ?? "").Replace('\\', '/').Trim().TrimEnd('/');
            string combined = basePath is "" or "."
                ? relative
                : relative.Length == 0 ? basePath : basePath + "/" + relative;
            destination = Paths.SafeRelative(combined);
            return true;
        }
        catch (PackageException)
        {
            return false;
        }
    }

    private static string NormalizeSource(string value)
    {
        string path = (value ?? "").Replace('\\', '/').Trim();
        while (path.StartsWith("./", StringComparison.Ordinal))
        {
            path = path[2..];
        }

        return path.TrimEnd('/');
    }

    private static bool IsFomodMetadata(string path)
    {
        string normalized = path.Replace('\\', '/').TrimStart('/');
        return normalized.Equals("fomod", StringComparison.OrdinalIgnoreCase)
            || normalized.StartsWith("fomod/", StringComparison.OrdinalIgnoreCase)
            || normalized.Contains("/fomod/", StringComparison.OrdinalIgnoreCase);
    }

    private static string OptionLabel(
        FomodStep step,
        FomodGroup group,
        FomodOption option,
        int optionIndex)
    {
        var parts = new[] { step.Name, group.Name, option.Name }
            .Where(part => part.Length > 0)
            .Take(3)
            .ToList();
        return parts.Count == 0 ? $"FOMOD option {optionIndex + 1}" : string.Join(" · ", parts);
    }

    private static string CleanLabel(string value)
    {
        string text = new string(value.Where(character => !char.IsControl(character)).Take(MaxLabel).ToArray())
            .Trim();
        return text.Length == 0 ? "FOMOD option" : text;
    }

    private static string CleanDescription(string value)
    {
        string text = new string(value
                .Where(character => !char.IsControl(character))
                .Take(MaxDescription)
                .ToArray())
            .Trim();
        return text.Length == 0 ? "Declared FOMOD option files." : text;
    }
}
