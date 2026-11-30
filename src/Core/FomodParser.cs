using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Xml;
using System.Xml.Linq;

namespace ViModManager.Core;

/// <summary>
/// A declared FOMOD file or folder mapping. It is inert data; no installer code is run and no
/// condition or dependency rule is resolved.
/// </summary>
public sealed record FomodFileMapping(string Source, string Destination, bool IsFolder);

/// <summary>A flag an option provides, or one a dependency rule requires.</summary>
public sealed record FomodFlag(string Name, string Value);

/// <summary>A declared file requirement. State is Active or Inactive; nothing is executed.</summary>
public sealed record FomodFileDependency(string File, bool Active);

/// <summary>A read-only description of a FOMOD installer wizard. No scripts or installers are run.</summary>
public sealed record FomodOption(
    string Name,
    string Description,
    IReadOnlyList<FomodFileMapping> Files,
    IReadOnlyList<FomodFlag> Flags,
    IReadOnlyList<FomodFlag> FlagDependencies,
    IReadOnlyList<FomodFileDependency> FileDependencies,
    string DependencyType);
public sealed record FomodGroup(
    string Name,
    string Type,
    string Selection,
    IReadOnlyList<FomodOption> Options);
public sealed record FomodStep(string Name, IReadOnlyList<FomodGroup> Groups);
public sealed record FomodModule(
    string Name,
    string Author,
    string Description,
    IReadOnlyList<FomodFileMapping> RequiredFiles,
    IReadOnlyList<FomodFileMapping> ConditionalFiles,
    IReadOnlyList<FomodStep> Steps);

/// <summary>Parsed FOMOD metadata and the package entry names it was read beside.</summary>
public sealed record FomodPackage(FomodModule? Module, IReadOnlyList<string> Entries);

/// <summary>
/// Parses the published, plain-XML FOMOD <c>ModuleConfig.xml</c> shape. DTDs and external
/// entities are prohibited, the document is size-bounded, and files are read from a ZIP without
/// extraction. Declared file mappings are exposed as data; installer scripts, dependency
/// conditions and selection logic are never executed or resolved.
/// </summary>
public static class FomodParser
{
    public const string RelativePath = "fomod/ModuleConfig.xml";
    private const int MaxXmlBytes = 256 * 1024;
    private const int MaxText = 240;
    private const int MaxPath = 1024;
    private const int MaxSteps = 32;
    private const int MaxGroups = 64;
    private const int MaxOptions = 200;
    private const int MaxMappings = 500;

    public static FomodModule Read(string xml)
    {
        if (xml.Length > MaxXmlBytes)
        {
            throw new PackageException("The FOMOD configuration is too large to inspect safely.");
        }

        var settings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            IgnoreComments = true,
            IgnoreWhitespace = true,
            CloseInput = true,
            MaxCharactersInDocument = MaxXmlBytes,
        };
        try
        {
            using var stringReader = new StringReader(xml);
            using XmlReader reader = XmlReader.Create(stringReader, settings);
            XDocument document = XDocument.Load(reader);
            return Parse(document.Root);
        }
        catch (XmlException)
        {
            throw new PackageException("The FOMOD configuration is not valid XML.");
        }
    }

    public static FomodModule? ReadFromPackage(string packagePath) =>
        ReadPackage(packagePath).Module;

    /// <summary>
    /// Reads the FOMOD entry and the archive's file names in one pass. A missing or unreadable
    /// FOMOD leaves <see cref="FomodPackage.Module"/> null without rejecting the package.
    /// </summary>
    public static FomodPackage ReadPackage(string packagePath)
    {
        var entries = new List<string>();
        if (!File.Exists(packagePath))
        {
            return new FomodPackage(null, entries);
        }

        try
        {
            using ZipArchive archive = Packages.OpenArchive(packagePath);
            foreach (ZipArchiveEntry candidate in archive.Entries)
            {
                if (candidate.Name.Length > 0)
                {
                    entries.Add(candidate.FullName.Replace('\\', '/'));
                }
            }

            // Resolve through the same single-wrapper stripping used by auto-deploy, so a
            // package with one top-level folder still exposes its FOMOD declaration.
            string? rawPath = Packages.EntrySourceMap(entries)
                .Where(pair => string.Equals(pair.Key, RelativePath, StringComparison.OrdinalIgnoreCase))
                .Select(pair => pair.Value)
                .FirstOrDefault();
            ZipArchiveEntry? entry = rawPath is null
                ? null
                : archive.Entries.FirstOrDefault(candidate =>
                    string.Equals(Normalize(candidate.FullName), Normalize(rawPath), StringComparison.OrdinalIgnoreCase));
            if (entry is null || entry.Length > MaxXmlBytes)
            {
                return new FomodPackage(null, entries);
            }

            using var stream = new MemoryStream();
            using (Stream input = entry.Open())
            {
                byte[] buffer = new byte[8192];
                int read;
                while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
                {
                    stream.Write(buffer, 0, read);
                    if (stream.Length > MaxXmlBytes)
                    {
                        throw new PackageException("The FOMOD configuration is too large to inspect safely.");
                    }
                }
            }

            return new FomodPackage(
                Read(System.Text.Encoding.UTF8.GetString(stream.ToArray())),
                entries);
        }
        catch (Exception exception) when (exception is PackageException or IOException
            or InvalidDataException or UnauthorizedAccessException or XmlException)
        {
            return new FomodPackage(null, entries);
        }
    }

    private static string Normalize(string path) => path.Replace('\\', '/').TrimStart('/');

    private static FomodModule Parse(XElement? root)
    {
        if (root is null || !string.Equals(root.Name.LocalName, "module", StringComparison.OrdinalIgnoreCase))
        {
            throw new PackageException("The FOMOD configuration has no module root.");
        }

        var steps = new List<FomodStep>();
        XElement? installSteps = Element(root, "installSteps");
        if (installSteps is not null)
        {
            foreach (XElement step in installSteps.Elements().Take(MaxSteps))
            {
                if (!string.Equals(step.Name.LocalName, "installStep", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var groups = new List<FomodGroup>();
                foreach (XElement group in step.Elements().Take(MaxGroups))
                {
                    string type = group.Name.LocalName;
                    if (!type.Equals("group", StringComparison.OrdinalIgnoreCase)
                        && !type.Equals("requiredGroup", StringComparison.OrdinalIgnoreCase)
                        && !type.Equals("optionalGroup", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    var options = new List<FomodOption>();
                    foreach (XElement plugin in group.Elements().Take(MaxOptions))
                    {
                        if (!plugin.Name.LocalName.Equals("plugin", StringComparison.OrdinalIgnoreCase))
                        {
                            continue;
                        }

                        var (flagDependencies, fileDependencies, dependencyType) = Dependencies(plugin);
                        options.Add(new FomodOption(
                            Clean(Attribute(plugin, "name")),
                            Clean(Text(Element(plugin, "description"))),
                            Files(plugin),
                            Flags(plugin),
                            flagDependencies,
                            fileDependencies,
                            dependencyType));
                    }

                    groups.Add(new FomodGroup(
                        Clean(Attribute(group, "name")),
                        type,
                        SelectionFor(group, type),
                        options));
                }

                steps.Add(new FomodStep(Clean(Attribute(step, "name")), groups));
            }
        }

        return new FomodModule(
            Clean(Text(Element(root, "name"))),
            Clean(Text(Element(root, "author"))),
            Clean(Text(Element(root, "description"))),
            Files(root, "requiredInstallFiles"),
            ConditionalFiles(root),
            steps);
    }

    /// <summary>
    /// Reads only explicit file and folder declarations. Priorities, flags and condition rules
    /// are ignored because they describe installer behavior that this app does not run.
    /// </summary>
    private static IReadOnlyList<FomodFileMapping> Files(
        XElement parent,
        string containerName = "files")
    {
        XElement? files = Element(parent, containerName);
        if (files is null)
        {
            return Array.Empty<FomodFileMapping>();
        }

        var mappings = new List<FomodFileMapping>();
        foreach (XElement element in files.Elements().Take(MaxMappings))
        {
            FomodFileMapping? mapping = Mapping(element);
            if (mapping is not null)
            {
                mappings.Add(mapping);
            }
        }

        return mappings;
    }

    /// <summary>
    /// Collects condition-gated declarations so they can be excluded from the unconditional base
    /// set. Their conditions are never evaluated and they are never deployed automatically.
    /// </summary>
    private static IReadOnlyList<FomodFileMapping> ConditionalFiles(XElement root)
    {
        XElement? conditional = Element(root, "conditionalFileInstalls");
        if (conditional is null)
        {
            return Array.Empty<FomodFileMapping>();
        }

        var mappings = new List<FomodFileMapping>();
        foreach (XElement element in conditional.Descendants().Take(MaxMappings))
        {
            FomodFileMapping? mapping = Mapping(element);
            if (mapping is not null)
            {
                mappings.Add(mapping);
            }
        }

        return mappings;
    }

    private static FomodFileMapping? Mapping(XElement element)
    {
        string type = element.Name.LocalName.ToLowerInvariant();
        if (type != "file" && type != "folder")
        {
            return null;
        }

        string source = CleanPath(Attribute(element, "source"));
        string destination = CleanPath(Attribute(element, "destination"));
        if (source.Length == 0)
        {
            return null;
        }

        if (destination.Length == 0)
        {
            if (type != "folder")
            {
                return null;
            }

            destination = ".";
        }

        return new FomodFileMapping(source, destination, type == "folder");
    }

    private static string SelectionFor(XElement group, string elementType)
    {
        string declared = Clean(Attribute(group, "type"));
        if (declared.Length > 0)
        {
            return declared;
        }

        return elementType.Equals("requiredGroup", StringComparison.OrdinalIgnoreCase)
            ? "SelectExactlyOne"
            : "SelectAny";
    }

    private static IReadOnlyList<FomodFlag> Flags(XElement plugin)
    {
        XElement? container = Element(plugin, "conditionFlags");
        if (container is null)
        {
            return Array.Empty<FomodFlag>();
        }

        var flags = new List<FomodFlag>();
        foreach (XElement element in container.Elements().Take(32))
        {
            if (!element.Name.LocalName.Equals("flag", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            string name = Clean(Attribute(element, "name"));
            if (name.Length > 0)
            {
                flags.Add(new FomodFlag(name, Clean(element.Value)));
            }
        }

        return flags;
    }

    private static (IReadOnlyList<FomodFlag> Flags, IReadOnlyList<FomodFileDependency> Files, string Type)
        Dependencies(XElement plugin)
    {
        XElement? container = Element(plugin, "dependencies");
        if (container is null)
        {
            return (Array.Empty<FomodFlag>(), Array.Empty<FomodFileDependency>(), "And");
        }

        var flags = new List<FomodFlag>();
        var files = new List<FomodFileDependency>();
        foreach (XElement element in container.Elements().Take(32))
        {
            string kind = element.Name.LocalName.ToLowerInvariant();
            if (kind == "flagdependency")
            {
                string name = Clean(Attribute(element, "flag"));
                if (name.Length > 0)
                {
                    flags.Add(new FomodFlag(name, Clean(Attribute(element, "value"))));
                }
            }
            else if (kind == "filedependency")
            {
                string file = CleanPath(Attribute(element, "file"));
                if (file.Length == 0)
                {
                    continue;
                }

                string state = Clean(Attribute(element, "state"));
                bool active = !state.Equals("Inactive", StringComparison.OrdinalIgnoreCase)
                    && !state.Equals("Missing", StringComparison.OrdinalIgnoreCase);
                files.Add(new FomodFileDependency(file, active));
            }
        }

        string type = Clean(Attribute(container, "dependencyType"));
        return (flags, files, type.Length == 0 ? "And" : type);
    }

    private static XElement? Element(XElement parent, string name) =>
        parent.Elements().FirstOrDefault(element =>
            string.Equals(element.Name.LocalName, name, StringComparison.OrdinalIgnoreCase));

    private static string Attribute(XElement element, string name) =>
        element.Attributes().FirstOrDefault(attribute =>
            string.Equals(attribute.Name.LocalName, name, StringComparison.OrdinalIgnoreCase))?.Value ?? "";

    private static string Text(XElement? element) => element?.Value ?? "";

    private static string Clean(string? value) =>
        new string((value ?? "").Where(character => !char.IsControl(character)).Take(MaxText).ToArray()).Trim();

    private static string CleanPath(string? value) =>
        new string((value ?? "").Where(character => !char.IsControl(character)).Take(MaxPath).ToArray())
            .Trim()
            .Replace('\\', '/');
}
