using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using ViModManager.Core;
using ViModManager.Models;
using Xunit;

namespace ViModManager.Tests;

/// <summary>
/// The converter rewrites declared FOMOD file and folder mappings into a standard manifest
/// package with optional file groups. Installer scripts, conditions and the fomod folder itself
/// never enter the converted package, and every declared destination is validated first.
/// </summary>
public sealed class FomodConverterTests : IDisposable
{
    private readonly string _root;

    public FomodConverterTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "vimm-fomod-convert-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_root))
            {
                Directory.Delete(_root, true);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Best-effort cleanup for a temp directory.
        }
    }

    [Fact]
    public void ConvertsDeclaredMappingsIntoBaseFilesAndSelectableGroups()
    {
        string source = Source("converted",
            ("fomod/ModuleConfig.xml", Module("Converted pack",
                """
                <requiredInstallFiles>
                  <file source="base/core.ini" destination="mods/core.ini"/>
                </requiredInstallFiles>
                """,
                """
                <installSteps>
                  <installStep name="Resolution">
                    <optionalGroup name="Textures">
                      <plugin name="2K">
                        <description>2K textures</description>
                        <files><file source="options/2k/tex.dds" destination="textures/tex.dds"/></files>
                      </plugin>
                      <plugin name="4K">
                        <description>4K textures</description>
                        <files><file source="options/4k/tex.dds" destination="textures/tex.dds"/></files>
                      </plugin>
                    </optionalGroup>
                  </installStep>
                </installSteps>
                """)),
            ("base/core.ini", "[core]"),
            ("options/2k/tex.dds", "2k"),
            ("options/4k/tex.dds", "4k"));

        FomodConvertResult result = FomodConverter.Convert(source, Output("converted"));

        Assert.Equal("converted-pack", result.Id);
        Assert.Equal(3, result.FileCount);
        Assert.Equal(2, result.GroupCount);

        JsonObject manifest = Assert.IsType<JsonObject>(Packages.Inspect(result.PackagePath).Manifest);
        Assert.Equal("Converted pack", manifest["name"]!.GetValue<string>());
        Assert.Contains(Packages.Files(manifest), file => file.Destination == "mods/core.ini");

        JsonArray groups = manifest["file_groups"]!.AsArray();
        Assert.Equal(2, groups.Count);
        Assert.Equal("Resolution · Textures · 2K", groups[0]!["label"]!.GetValue<string>());
        Assert.Equal("textures/tex.dds", groups[0]!["files"]![0]!["destination"]!.GetValue<string>());
        Assert.False(groups[0]!["default"]!.GetValue<bool>());

        // The converted archive imports like any other package, with the same two choices.
        ModManager manager = NewManager();
        var (mod, _) = manager.ImportPackage(result.PackagePath);
        Assert.Equal(2, manager.GroupsFor(mod).Count);
        Assert.Contains(manager.FilesFor(mod), file => file.Destination == "mods/core.ini");
    }

    [Fact]
    public void DropsFomodMetadataAndInstallerScripts()
    {
        string source = Source("scripts",
            ("fomod/ModuleConfig.xml", Module("Script fixture", "", "")),
            ("fomod/script.cs", "throw new Exception(\"never run\");"),
            ("payload/readme.txt", "payload"));

        FomodConvertResult result = FomodConverter.Convert(source, Output("scripts"));

        HashSet<string> entries = Packages.Inspect(result.PackagePath).Entries
            .Select(entry => entry.Replace('\\', '/'))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        Assert.Contains("payload/readme.txt", entries);
        Assert.DoesNotContain(entries, entry =>
            entry.Equals("fomod/script.cs", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(entries, entry =>
            entry.StartsWith("fomod/", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void ConvertsFomodInsideASingleWrapperFolder()
    {
        string source = Source("wrapped",
            ("Pack/fomod/ModuleConfig.xml", Module("Wrapped pack", "",
                """
                <installSteps>
                  <installStep name="Resolution">
                    <optionalGroup name="Textures">
                      <plugin name="2K">
                        <description>2K textures</description>
                        <files><file source="options/2k/tex.dds" destination="textures/tex.dds"/></files>
                      </plugin>
                    </optionalGroup>
                  </installStep>
                </installSteps>
                """)),
            ("Pack/options/2k/tex.dds", "2k"));

        FomodConvertResult result = FomodConverter.Convert(source, Output("wrapped"));

        JsonObject manifest = Assert.IsType<JsonObject>(Packages.Inspect(result.PackagePath).Manifest);
        JsonArray groups = manifest["file_groups"]!.AsArray();
        Assert.Single(groups);
        Assert.Equal("Pack/options/2k/tex.dds",
            groups[0]!["files"]![0]!["source"]!.GetValue<string>());
    }

    [Fact]
    public void RejectsAnArchiveWithoutAFomodConfiguration()
    {
        string source = Source("plain", ("payload/readme.txt", "payload"));
        string output = Output("plain");

        PackageException exception = Assert.Throws<PackageException>(
            () => FomodConverter.Convert(source, output));
        Assert.Contains("nothing to convert", exception.Message, StringComparison.OrdinalIgnoreCase);
        Assert.False(File.Exists(output));
    }

    [Fact]
    public void SkipsUnsafeDeclaredDestinationsInsteadOfWritingThem()
    {
        string source = Source("unsafe",
            ("fomod/ModuleConfig.xml", Module("Unsafe pack", "",
                """
                <installSteps>
                  <installStep name="Escape">
                    <optionalGroup name="Options">
                      <plugin name="Escape">
                        <description>Escapes the target folder</description>
                        <files><file source="options/evil.dds" destination="../escape.dds"/></files>
                      </plugin>
                    </optionalGroup>
                  </installStep>
                </installSteps>
                """)),
            ("options/evil.dds", "payload"));

        string output = Output("unsafe");
        FomodConvertResult result = FomodConverter.Convert(source, output);

        Assert.Equal(0, result.GroupCount);
        Assert.NotEmpty(result.Notes);
        JsonObject manifest = Assert.IsType<JsonObject>(Packages.Inspect(output).Manifest);
        Assert.False(manifest.ContainsKey("file_groups"));
        Assert.DoesNotContain(Packages.Files(manifest),
            file => file.Destination.Contains("..", StringComparison.Ordinal));
    }

    [Fact]
    public void CancelledConversionLeavesNoPartialOutput()
    {
        string source = Source("cancelled",
            ("fomod/ModuleConfig.xml", Module("Cancelled", "", "")),
            ("payload/readme.txt", "payload"));
        string output = Output("cancelled");

        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        Assert.ThrowsAny<OperationCanceledException>(() =>
            FomodConverter.Convert(source, output, null, cancellation.Token));

        Assert.False(File.Exists(output));
        Assert.False(File.Exists(output + ".part"));
    }

    [Fact]
    public void ARejectedConversionKeepsAnExistingTargetFile()
    {
        string output = Output("kept");
        Directory.CreateDirectory(Path.GetDirectoryName(output)!);
        File.WriteAllText(output, "previous");

        string source = Source("broken", ("fomod/ModuleConfig.xml", "<module><name>Broken"));

        Assert.Throws<PackageException>(() => FomodConverter.Convert(source, output));
        Assert.Equal("previous", File.ReadAllText(output));
    }

    private static string Module(string name, string required, string steps) => $"""
        <module>
          <name>{name}</name>
          <author>Fixture author</author>
          {required}
          {steps}
        </module>
        """;

    private ModManager NewManager()
    {
        string data = Path.Combine(_root, "data-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(data);
        return new ModManager(
            new JsonStore<ModDatabase>(Path.Combine(data, "mods.json")),
            new JsonStore<HistoryDatabase>(Path.Combine(data, "history.json")),
            Path.Combine(_root, "mods"),
            Path.Combine(_root, "backups"));
    }

    private string Output(string stem) =>
        Path.Combine(_root, "out-" + Guid.NewGuid().ToString("N"), stem + "-vmm.zip");

    private string Source(string stem, params (string Name, string Body)[] files)
    {
        string path = Path.Combine(_root, stem + ".zip");
        using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (var (name, body) in files)
        {
            using var writer = new StreamWriter(
                archive.CreateEntry(name).Open(), new UTF8Encoding(false));
            writer.Write(body);
        }

        return path;
    }
}
