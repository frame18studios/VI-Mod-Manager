using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Xml;
using System.Xml.Linq;

namespace ViModManager.Core;

/// <summary>
/// A read-only description of an OpenIV Package 2.2 assembly.xml. Only plain loose
/// <c>add</c> commands become deployable files; everything that would edit an RPF,
/// text file or other game content is reported as a refusal instead.
/// </summary>
public sealed class OivTranslation
{
    public string Name { get; init; } = "";
    public string Version { get; init; } = "";
    public string Author { get; init; } = "";
    public string Description { get; init; } = "";

    /// <summary>Loose files that can be deployed; each Source is the exact ZIP entry name.</summary>
    public List<PackageFile> Files { get; init; } = new();

    /// <summary>Concise, display-ready reasons why other commands were not imported.</summary>
    public List<string> Refusals { get; init; } = new();

    public bool HasLooseFiles => Files.Count > 0;
}

/// <summary>
/// Translates the declarative part of an OpenIV package without ever running its script.
/// No package content is extracted, executed, or written to disk.
/// </summary>
public static class OivPackage
{
    private const string ManifestName = "assembly.xml";
    private const string ContentRoot = "content";

    /// <summary>Elements that only describe or group data, never an operation to perform.</summary>
    private static readonly HashSet<string> StructuralElements = new(StringComparer.OrdinalIgnoreCase)
    {
        "assembly", "manifest", "package", "files", "name", "version", "author", "description",
        "dependencies", "dependency", "metadata", "info", "properties", "property",
        "settings", "setting",
    };

    private static readonly HashSet<string> ArchiveCommands = new(StringComparer.OrdinalIgnoreCase)
    {
        "archive", "rpf", "container",
    };

    private static readonly HashSet<string> ContentCommands = new(StringComparer.OrdinalIgnoreCase)
    {
        "text", "xml", "pso", "delete", "replace", "remove", "rename", "copy", "move",
        "patch", "script", "execute", "exec", "command", "cmd", "registry", "reg", "ini",
    };

    private static readonly HashSet<string> CommandAttributes = new(StringComparer.OrdinalIgnoreCase)
    {
        "source", "destination", "path", "target", "file",
    };

    /// <summary>
    /// File-type check only: an OpenIV package is still routed here when it happens to be
    /// a ZIP. Reading the package (and its ZIP signature) is <see cref="Translate"/>'s job.
    /// </summary>
    public static bool IsOiv(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        try
        {
            return string.Equals(Path.GetExtension(path), ".oiv", StringComparison.OrdinalIgnoreCase);
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    /// <summary>
    /// Reads the root assembly.xml of an OpenIV ZIP and reports what can be imported safely.
    /// Throws <see cref="PackageException"/> for malformed or unsafe input; never writes a file.
    /// </summary>
    public static OivTranslation Translate(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new PackageException("Choose an OpenIV package file first.");
        }

        if (!File.Exists(path))
        {
            throw new PackageException("OpenIV package file not found.");
        }

        using var archive = Packages.OpenArchive(path);

        // Only a root assembly.xml counts. A nested one is ordinary package data and must
        // never be treated as the installer description.
        ZipArchiveEntry? manifest = archive.Entries.FirstOrDefault(entry =>
            entry.Name.Length > 0
            && !entry.FullName.Contains('/')
            && !entry.FullName.Contains('\\')
            && string.Equals(entry.FullName, ManifestName, StringComparison.OrdinalIgnoreCase));
        if (manifest is null)
        {
            throw new PackageException($"The OpenIV package has no root {ManifestName}.");
        }

        if (manifest.Length > Packages.MaxManifestMetadataBytes)
        {
            throw new PackageException(
                $"{manifest.FullName} is too large to inspect safely; the maximum is {Packages.MaxManifestMetadataBytes} bytes. Payload sizes are not limited.");
        }

        XElement root = LoadManifest(manifest).Root
            ?? throw new PackageException($"{ManifestName} is empty.");

        var translation = new OivTranslation
        {
            Name = Metadata(root, "name"),
            Version = Metadata(root, "version"),
            Author = Metadata(root, "author"),
            Description = Metadata(root, "description"),
        };

        // Exact entry names are the deploy sources; the deploy stage looks pairs up verbatim.
        var entries = new Dictionary<string, ZipArchiveEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (ZipArchiveEntry entry in archive.Entries)
        {
            if (entry.Name.Length == 0 || entry.FullName.Contains('\\'))
            {
                continue; // directory entries and ambiguous names are never deploy sources
            }

            entries[entry.FullName] = entry;
        }

        var refusals = new Dictionary<(string Target, string Reason), int>();
        Walk(root, null, translation, entries, refusals);

        foreach (var group in refusals
            .OrderBy(group => group.Key.Target, StringComparer.OrdinalIgnoreCase)
            .ThenBy(group => group.Key.Reason, StringComparer.OrdinalIgnoreCase))
        {
            string verb = group.Value == 1 ? "command targets" : "commands target";
            translation.Refusals.Add($"{group.Value} {verb} {group.Key.Target} ({group.Key.Reason})");
        }

        Packages.ValidateDestinations(translation.Files);
        return translation;
    }

    /// <summary>
    /// Parses assembly.xml as inert data: DTDs, external entities and entity expansion are
    /// disabled, and the same metadata ceiling as other manifests applies.
    /// </summary>
    private static XDocument LoadManifest(ZipArchiveEntry entry)
    {
        var settings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersInDocument = Packages.MaxManifestMetadataBytes,
            CloseInput = true,
            IgnoreComments = true,
            IgnoreProcessingInstructions = true,
            IgnoreWhitespace = true,
        };

        try
        {
            using Stream stream = entry.Open();
            using XmlReader reader = XmlReader.Create(stream, settings);
            return XDocument.Load(reader, LoadOptions.None);
        }
        catch (XmlException exception)
        {
            throw new PackageException($"Invalid {entry.FullName}: {exception.Message}");
        }
        catch (InvalidDataException)
        {
            throw new PackageException($"The package entry is corrupt or unreadable: {entry.FullName}");
        }
    }

    private static string Metadata(XElement root, string localName) =>
        root.Elements()
            .FirstOrDefault(element => string.Equals(element.Name.LocalName, localName, StringComparison.OrdinalIgnoreCase))
            ?.Value.Trim() ?? "";

    private readonly record struct Blocked(string Target, string Reason);

    /// <summary>
    /// Walks the XML once. A non-null <paramref name="blocked"/> context means everything
    /// below it belongs to an unsupported command, so no descendant can become a loose file.
    /// </summary>
    private static void Walk(
        XElement element,
        Blocked? blocked,
        OivTranslation translation,
        IReadOnlyDictionary<string, ZipArchiveEntry> entries,
        Dictionary<(string Target, string Reason), int> refusals)
    {
        if (blocked is not null)
        {
            if (IsCommandLike(element))
            {
                Record(refusals, blocked.Value.Target, blocked.Value.Reason);
            }

            foreach (XElement child in element.Elements())
            {
                Walk(child, blocked, translation, entries, refusals);
            }

            return;
        }

        if (string.Equals(element.Name.LocalName, "add", StringComparison.OrdinalIgnoreCase))
        {
            if (!IsPlainAdd(element))
            {
                // A plain add without a usable source or destination is malformed; other
                // add shapes (for example a destination attribute) are not imported either.
                if (!element.HasElements && Attribute(element, "destination") is null)
                {
                    throw new PackageException("An assembly.xml add needs a source and a destination.");
                }

                Record(refusals, TargetFor(element), "unsupported add form is not imported");
                var rejected = new Blocked(TargetFor(element), "unsupported add form is not imported");
                foreach (XElement child in element.Elements())
                {
                    Walk(child, rejected, translation, entries, refusals);
                }

                return;
            }

            ImportAdd(element, translation, entries);
            return;
        }

        if (!IsStructural(element))
        {
            var rejected = new Blocked(TargetFor(element), ReasonFor(element));
            if (!HasCommandDescendant(element))
            {
                Record(refusals, rejected.Target, rejected.Reason);
            }

            foreach (XElement child in element.Elements())
            {
                Walk(child, rejected, translation, entries, refusals);
            }

            return;
        }

        foreach (XElement child in element.Elements())
        {
            Walk(child, null, translation, entries, refusals);
        }
    }

    private static bool IsPlainAdd(XElement element) =>
        !element.HasElements
        && Attribute(element, "source") is { Length: > 0 }
        && Attribute(element, "destination") is null
        && !string.IsNullOrWhiteSpace(element.Value);

    private static void ImportAdd(
        XElement element,
        OivTranslation translation,
        IReadOnlyDictionary<string, ZipArchiveEntry> entries)
    {
        string rawSource = Attribute(element, "source")!;
        string rawDestination = element.Value;

        // Paths.SafeRelative normalizes backslashes; OpenIV paths must not contain them.
        RejectBackslashes(rawSource, "source");
        RejectBackslashes(rawDestination, "destination");

        string source = Paths.SafeRelative(rawSource);
        string relative = source.StartsWith(ContentRoot + "/", StringComparison.OrdinalIgnoreCase)
            ? source
            : ContentRoot + "/" + source;
        string destination = Paths.SafeRelative(rawDestination);

        if (!entries.TryGetValue(relative, out ZipArchiveEntry? entry))
        {
            throw new PackageException($"OpenIV source is missing from {ContentRoot}/: {Sanitize(rawSource)}");
        }

        translation.Files.Add(new PackageFile(entry.FullName, destination));
    }

    private static void RejectBackslashes(string value, string label)
    {
        if (value.Contains('\\'))
        {
            throw new PackageException($"OpenIV {label} paths cannot use backslashes: {Sanitize(value)}");
        }
    }

    private static string? Attribute(XElement element, string localName) =>
        element.Attributes()
            .FirstOrDefault(attribute => string.Equals(attribute.Name.LocalName, localName, StringComparison.OrdinalIgnoreCase))
            ?.Value;

    private static bool HasCommandAttributes(XElement element) =>
        element.HasAttributes && element.Attributes().Any(attribute => CommandAttributes.Contains(attribute.Name.LocalName));

    private static bool IsStructural(XElement element) =>
        StructuralElements.Contains(element.Name.LocalName) && !HasCommandAttributes(element);

    private static bool IsCommandLike(XElement element) =>
        !IsStructural(element);

    private static bool HasCommandDescendant(XElement element) =>
        element.Elements().Any(child => IsCommandLike(child) || HasCommandDescendant(child));

    private static string ReasonFor(XElement element)
    {
        string name = element.Name.LocalName;
        if (ArchiveCommands.Contains(name))
        {
            return "archive editing is not supported";
        }

        if (ContentCommands.Contains(name))
        {
            return "content editing is not supported";
        }

        return "unsupported command is not imported";
    }

    /// <summary>Uses only attribute data for display; script bodies are never read into refusals.</summary>
    private static string TargetFor(XElement element)
    {
        foreach (string name in new[] { "source", "destination", "target", "path", "file" })
        {
            string? value = Attribute(element, name);
            if (!string.IsNullOrWhiteSpace(value))
            {
                string target = Sanitize(value);
                return target.Length == 0 ? element.Name.LocalName : target;
            }
        }

        return element.Name.LocalName;
    }

    private static string Sanitize(string value)
    {
        string text = new(value.Trim().Where(character => !char.IsControl(character)).Take(120).ToArray());
        return text.Length == 0 ? "unknown target" : text;
    }

    private static void Record(
        Dictionary<(string Target, string Reason), int> refusals,
        string target,
        string reason)
    {
        var key = (target, reason);
        refusals.TryGetValue(key, out int count);
        refusals[key] = count + 1;
    }
}
