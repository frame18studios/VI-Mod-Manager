using System;
using System.IO;
using System.IO.Compression;
using System.Text;
using ViModManager.Core;
using Xunit;

namespace ViModManager.Tests;

/// <summary>Read-only translation of real-shape OpenIV ZIP fixtures; no UI or installation involved.</summary>
public sealed class OivPackageTests : IDisposable
{
    private readonly string _root;

    public OivPackageTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "vimm-oiv-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Best-effort cleanup only.
        }
    }

    [Fact]
    public void LooseAddsAreTranslatedWithoutRefusals()
    {
        string path = WriteOiv("loose.oiv",
            ("assembly.xml", Assembly("""
                <name>Sample Mod</name>
                <version>1.2.3</version>
                <author>Test Author</author>
                <description>Loose files only</description>
                <files>
                  <add source="content/x.txt">x.txt</add>
                  <add source="content/sub/y.txt">scripts/y.txt</add>
                </files>
                """)),
            ("content/x.txt", "x payload"),
            ("content/sub/y.txt", "y payload"));

        Assert.True(OivPackage.IsOiv(path));
        OivTranslation translation = OivPackage.Translate(path);

        Assert.Equal("Sample Mod", translation.Name);
        Assert.Equal("1.2.3", translation.Version);
        Assert.Equal("Test Author", translation.Author);
        Assert.Equal("Loose files only", translation.Description);
        Assert.Equal(2, translation.Files.Count);
        Assert.Contains(new PackageFile("content/x.txt", "x.txt"), translation.Files);
        Assert.Contains(new PackageFile("content/sub/y.txt", "scripts/y.txt"), translation.Files);
        Assert.Empty(translation.Refusals);
        Assert.True(translation.HasLooseFiles);
    }

    [Fact]
    public void AddsInsideArchiveAreRefusedAndNotImported()
    {
        string path = WriteOiv("archive-only.oiv",
            ("assembly.xml", Assembly("""
                <files>
                  <archive source="x64e.rpf" type="RPF">
                    <add source="content/p.bin">x64e/p.bin</add>
                  </archive>
                </files>
                """)),
            ("content/p.bin", "binary payload"));

        OivTranslation translation = OivPackage.Translate(path);

        Assert.NotEmpty(translation.Refusals);
        Assert.Contains(translation.Refusals, line => line.Contains("x64e.rpf", StringComparison.Ordinal));
        Assert.Contains(translation.Refusals, line => line.Contains("archive editing is not supported", StringComparison.Ordinal));
        Assert.Equal("1 command targets x64e.rpf (archive editing is not supported)", Assert.Single(translation.Refusals));
        Assert.Empty(translation.Files);
        Assert.False(translation.HasLooseFiles);
    }

    [Fact]
    public void MixedPackageKeepsLooseAddsAndCountsRefusals()
    {
        string path = WriteOiv("mixed.oiv",
            ("assembly.xml", Assembly("""
                <files>
                  <add source="content/readme.txt">readme.txt</add>
                  <archive source="x64e.rpf" type="RPF">
                    <add source="content/a.bin">x64e/a.bin</add>
                    <delete path="x64e/old.bin" />
                  </archive>
                </files>
                """)),
            ("content/readme.txt", "read me"),
            ("content/a.bin", "binary payload"));

        OivTranslation translation = OivPackage.Translate(path);

        Assert.Equal(new[] { new PackageFile("content/readme.txt", "readme.txt") }, translation.Files);
        Assert.True(translation.HasLooseFiles);
        Assert.Equal("2 commands target x64e.rpf (archive editing is not supported)", Assert.Single(translation.Refusals));
    }

    [Fact]
    public void MalformedXmlAndUnsafeSourcesAreRejected()
    {
        string malformed = WriteOiv("malformed.oiv",
            ("assembly.xml", "<assembly><files><add source=\"content/x.txt\">x.txt</files></assembly>"),
            ("content/x.txt", "x"));
        Assert.Throws<PackageException>(() => OivPackage.Translate(malformed));

        string traversal = WriteOiv("traversal.oiv",
            ("assembly.xml", Assembly("""
                <files>
                  <add source="content/../outside.txt">outside.txt</add>
                </files>
                """)),
            ("outside.txt", "x"));
        Assert.Throws<PackageException>(() => OivPackage.Translate(traversal));

        string backslash = WriteOiv("backslash.oiv",
            ("assembly.xml", Assembly("""
                <files>
                  <add source="content\\x.txt">x.txt</add>
                </files>
                """)),
            ("content/x.txt", "x"));
        Assert.Throws<PackageException>(() => OivPackage.Translate(backslash));

        string absolute = WriteOiv("absolute.oiv",
            ("assembly.xml", Assembly("""
                <files>
                  <add source="/content/x.txt">x.txt</add>
                </files>
                """)),
            ("content/x.txt", "x"));
        Assert.Throws<PackageException>(() => OivPackage.Translate(absolute));
    }

    [Fact]
    public void NestedAssemblyXmlIsNotTreatedAsRoot()
    {
        string nestedOnly = WriteOiv("nested-only.oiv",
            ("nested/assembly.xml", Assembly("""
                <files>
                  <add source="content/x.txt">x.txt</add>
                </files>
                """)),
            ("content/x.txt", "x"));
        Assert.Throws<PackageException>(() => OivPackage.Translate(nestedOnly));

        string withRoot = WriteOiv("nested-and-root.oiv",
            ("nested/assembly.xml", "<this is not XML"),
            ("assembly.xml", Assembly("""
                <files>
                  <add source="content/x.txt">x.txt</add>
                </files>
                """)),
            ("content/x.txt", "x"));
        OivTranslation translation = OivPackage.Translate(withRoot);

        Assert.Equal(new[] { new PackageFile("content/x.txt", "x.txt") }, translation.Files);
        Assert.Empty(translation.Refusals);
    }

    [Fact]
    public void DtdIsNeverProcessed()
    {
        string path = WriteOiv("dtd.oiv",
            ("assembly.xml", """
                <?xml version="1.0" encoding="utf-8"?>
                <!DOCTYPE assembly SYSTEM "file:///C:/Windows/win.ini">
                <assembly><description>no external data</description></assembly>
                """));

        Assert.Throws<PackageException>(() => OivPackage.Translate(path));
    }

    private string WriteOiv(string fileName, params (string Entry, string Text)[] entries)
    {
        string path = Path.Combine(_root, fileName);
        using (var stream = File.Open(path, FileMode.CreateNew, FileAccess.Write))
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create))
        {
            foreach ((string entry, string text) in entries)
            {
                ZipArchiveEntry item = archive.CreateEntry(entry, CompressionLevel.Fastest);
                using var writer = new StreamWriter(item.Open(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
                writer.Write(text);
            }
        }

        return path;
    }

    private static string Assembly(string body) =>
        "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n"
        + "<assembly xmlns=\"urn:schemas-microsoft-com:asm.v1\" manifestVersion=\"1.0\">"
        + body
        + "</assembly>";
}
