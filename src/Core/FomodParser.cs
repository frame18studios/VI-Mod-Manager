using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Xml;
using System.Xml.Linq;

namespace ViModManager.Core;

/// <summary>A read-only description of a FOMOD installer wizard. No scripts or installers are run.</summary>
public sealed record FomodOption(string Name, string Description);
public sealed record FomodGroup(string Name, string Type, IReadOnlyList<FomodOption> Options);
public sealed record FomodStep(string Name, IReadOnlyList<FomodGroup> Groups);
public sealed record FomodModule(
    string Name,
    string Author,
    string Description,
    IReadOnlyList<FomodStep> Steps);

/// <summary>
/// Parses the published, plain-XML FOMOD <c>ModuleConfig.xml</c> shape for preview purposes only.
/// DTDs and external entities are prohibited, the document is size-bounded, and files are read
/// from a ZIP without extraction. It does not decide which files a FOMOD would install.
/// </summary>
public static class FomodParser
{
    public const string RelativePath = "fomod/ModuleConfig.xml";
    private const int MaxXmlBytes = 256 * 1024;
    private const int MaxText = 240;
    private const int MaxSteps = 32;
    private const int MaxGroups = 64;
    private const int MaxOptions = 200;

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

    public static FomodModule? ReadFromPackage(string packagePath)
    {
        if (!File.Exists(packagePath))
        {
            return null;
        }

        try
        {
            using ZipArchive archive = Packages.OpenArchive(packagePath);
            ZipArchiveEntry? entry = archive.Entries.FirstOrDefault(candidate =>
                string.Equals(Normalize(candidate.FullName), RelativePath, StringComparison.OrdinalIgnoreCase));
            if (entry is null || entry.Length > MaxXmlBytes)
            {
                return null;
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

            return Read(System.Text.Encoding.UTF8.GetString(stream.ToArray()));
        }
        catch (Exception exception) when (exception is PackageException or IOException
            or InvalidDataException or UnauthorizedAccessException or XmlException)
        {
            return null;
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

                        options.Add(new FomodOption(
                            Clean(Attribute(plugin, "name")),
                            Clean(Text(Element(plugin, "description")))));
                    }

                    groups.Add(new FomodGroup(
                        Clean(Attribute(group, "name")),
                        type,
                        options));
                }

                steps.Add(new FomodStep(Clean(Attribute(step, "name")), groups));
            }
        }

        return new FomodModule(
            Clean(Text(Element(root, "name"))),
            Clean(Text(Element(root, "author"))),
            Clean(Text(Element(root, "description"))),
            steps);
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
}
