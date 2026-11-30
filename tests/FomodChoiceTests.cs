using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using ViModManager.Core;
using ViModManager.Models;
using Xunit;

namespace ViModManager.Tests;

/// <summary>
/// Declarative FOMOD choices: explicit file/folder declarations become selectable groups, while
/// scripts, conditions and installer logic remain unread and unexecuted.
/// </summary>
public sealed class FomodChoiceTests : IDisposable
{
    private readonly string _root;

    public FomodChoiceTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "vimm-fomod-" + Guid.NewGuid().ToString("N"));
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
    public void ParserExposesExplicitFileAndFolderMappings()
    {
        const string xml = """
        <module>
          <name>Texture installer</name>
          <installSteps>
            <installStep name="Resolution">
              <optionalGroup name="Textures">
                <plugin name="2K">
                  <description>2K textures</description>
                  <files>
                    <file source="options/2k/sky.dds" destination="textures/sky.dds"/>
                    <folder source="options/shared" destination="textures/shared"/>
                  </files>
                </plugin>
              </optionalGroup>
            </installStep>
          </installSteps>
        </module>
        """;

        FomodOption option = FomodParser.Read(xml).Steps.Single()
            .Groups.Single().Options.Single();
        Assert.Equal(2, option.Files.Count);
        Assert.Equal("options/2k/sky.dds", option.Files[0].Source);
        Assert.Equal("textures/sky.dds", option.Files[0].Destination);
        Assert.False(option.Files[0].IsFolder);
        Assert.True(option.Files[1].IsFolder);
    }

    [Fact]
    public void ManifestFreeFomodBecomesSelectableGroupsAndDeploysOnlyTheChoice()
    {
        const string xml = """
        <module>
          <name>Texture pack</name>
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
        </module>
        """;

        ModManager manager = NewManager();
        string package = Package("fomod-pack",
            ("fomod/ModuleConfig.xml", xml),
            ("base/readme.txt", "base"),
            ("options/2k/tex.dds", "2k"),
            ("options/4k/tex.dds", "4k"));
        var (mod, _) = manager.ImportPackage(package);

        Assert.True(mod.AutoDeploy);
        IReadOnlyList<FileGroup> groups = manager.GroupsFor(mod);
        Assert.Equal(new[] { "fomod-s1-g1-o1", "fomod-s1-g1-o2" }, groups.Select(group => group.Id));
        Assert.All(groups, group => Assert.False(group.DefaultSelected));
        Assert.Contains("Resolution · Textures · 2K", groups[0].Label);

        Assert.Equal(new[] { "base/readme.txt" },
            manager.FilesFor(mod).Select(file => file.Destination));
        Assert.DoesNotContain(manager.FilesFor(mod),
            file => file.Source.StartsWith("fomod/", StringComparison.Ordinal));

        // Both options target one destination, so selecting both is refused before any write.
        manager.SelectFileGroups(mod, groups.Select(group => group.Id).ToList());
        Assert.Throws<PackageException>(() => manager.FilesFor(mod));

        manager.SelectFileGroups(mod, new[] { groups[1].Id });
        List<PackageFile> selected = manager.FilesFor(mod);
        Assert.Contains(selected, file =>
            file.Source == "options/4k/tex.dds" && file.Destination == "textures/tex.dds");
        Assert.DoesNotContain(selected, file => file.Source == "options/2k/tex.dds");

        ModpackDocument document = manager.BuildModpack("FOMOD choices", null);
        Assert.Equal(new[] { groups[1].Id }, Assert.Single(document.Entries).SelectedGroups);

        string target = Target();
        manager.Install(mod, target);
        Assert.Equal("4k", File.ReadAllText(Path.Combine(target, "textures", "tex.dds")));
        Assert.Equal("base", File.ReadAllText(Path.Combine(target, "base", "readme.txt")));
        Assert.False(File.Exists(Path.Combine(target, "fomod", "ModuleConfig.xml")));
        Assert.False(File.Exists(Path.Combine(target, "options", "2k", "tex.dds")));
    }

    [Fact]
    public void FolderMappingsExpandAfterWrapperStripping()
    {
        const string xml = """
        <module>
          <name>Folder pack</name>
          <installSteps>
            <installStep name="Textures">
              <optionalGroup name="Size">
                <plugin name="Small">
                  <files><folder source="options/small" destination="textures"/></files>
                </plugin>
              </optionalGroup>
            </installStep>
          </installSteps>
        </module>
        """;

        ModManager manager = NewManager();
        string package = Package("wrapped-fomod",
            ("Wrapper/fomod/ModuleConfig.xml", xml),
            ("Wrapper/core/readme.txt", "base"),
            ("Wrapper/options/small/a.dds", "a"),
            ("Wrapper/options/small/b.dds", "b"));
        var (mod, _) = manager.ImportPackage(package);

        FileGroup group = Assert.Single(manager.GroupsFor(mod));
        Assert.Equal(new[] { "textures/a.dds", "textures/b.dds" },
            group.Files.Select(file => file.Destination).OrderBy(path => path));
        Assert.Equal(new[] { "core/readme.txt" },
            manager.FilesFor(mod).Select(file => file.Destination));
    }

    [Fact]
    public void RequiredInstallFilesUseTheirDeclaredDestinations()
    {
        const string xml = """
        <module>
          <name>Required files</name>
          <requiredInstallFiles>
            <file source="core/required.dds" destination="textures/required.dds"/>
            <folder source="core/shared" destination="shared"/>
          </requiredInstallFiles>
        </module>
        """;

        ModManager manager = NewManager();
        string package = Package("required-fomod",
            ("fomod/ModuleConfig.xml", xml),
            ("core/required.dds", "required"),
            ("core/shared/a.txt", "a"),
            ("core/readme.txt", "readme"));
        var (mod, _) = manager.ImportPackage(package);

        List<PackageFile> files = manager.FilesFor(mod);
        Assert.Contains(files, file =>
            file.Source == "core/required.dds" && file.Destination == "textures/required.dds");
        Assert.Contains(files, file =>
            file.Source == "core/shared/a.txt" && file.Destination == "shared/a.txt");
        Assert.Contains(files, file =>
            file.Source == "core/readme.txt" && file.Destination == "core/readme.txt");
        Assert.Empty(manager.GroupsFor(mod));
    }

    [Fact]
    public void ConditionalFileEntriesAreNotDeployedAutomatically()
    {
        const string xml = """
        <module>
          <name>Conditional pack</name>
          <conditionalFileInstalls>
            <patterns>
              <pattern>
                <files>
                  <file source="conditional/patch.dds" destination="textures/patch.dds"/>
                </files>
              </pattern>
            </patterns>
          </conditionalFileInstalls>
        </module>
        """;

        ModManager manager = NewManager();
        string package = Package("conditional-fomod",
            ("fomod/ModuleConfig.xml", xml),
            ("core/readme.txt", "readme"),
            ("conditional/patch.dds", "patch"));
        var (mod, _) = manager.ImportPackage(package);

        List<PackageFile> files = manager.FilesFor(mod);
        Assert.Equal(new[] { "core/readme.txt" }, files.Select(file => file.Destination));
        Assert.DoesNotContain(files, file => file.Source.StartsWith("conditional/", StringComparison.Ordinal));
    }

    [Fact]
    public void UnsafeOrMissingFomodDeclarationsAreSkippedWithNotes()
    {
        const string xml = """
        <module>
          <name>Broken pack</name>
          <installSteps>
            <installStep name="Resolution">
              <optionalGroup name="Textures">
                <plugin name="Escape">
                  <files><file source="options/tex.dds" destination="../escape.dds"/></files>
                </plugin>
                <plugin name="Missing">
                  <files><file source="options/missing.dds" destination="textures/missing.dds"/></files>
                </plugin>
              </optionalGroup>
            </installStep>
          </installSteps>
        </module>
        """;

        FomodModule module = FomodParser.Read(xml);
        FomodChoicePlan plan = FomodChoices.Build(module, new[]
        {
            "fomod/ModuleConfig.xml",
            "options/tex.dds",
        });

        Assert.Empty(plan.Groups);
        Assert.Empty(plan.BaseFiles);
        Assert.NotEmpty(plan.Notes);
    }

    [Fact]
    public void ManifestFileGroupsTakePrecedenceOverFomodChoices()
    {
        const string xml = """
        <module>
          <name>Preview only</name>
          <installSteps>
            <installStep name="Resolution">
              <optionalGroup name="Textures">
                <plugin name="2K">
                  <files><file source="options/tex.dds" destination="textures/tex.dds"/></files>
                </plugin>
              </optionalGroup>
            </installStep>
          </installSteps>
        </module>
        """;

        ModManager manager = NewManager();
        string package = Package("manifest-and-fomod",
            ("vmm-manifest.json", """
            {
              "id": "manifest-and-fomod",
              "name": "Manifest and FOMOD",
              "files": [ { "source": "base.txt", "destination": "base.txt" } ],
              "file_groups": [
                { "id": "manifest-choice",
                  "files": [ { "source": "extra.txt", "destination": "extra.txt" } ] }
              ]
            }
            """),
            ("base.txt", "base"),
            ("extra.txt", "extra"),
            ("fomod/ModuleConfig.xml", xml),
            ("options/tex.dds", "fomod option"));
        var (mod, _) = manager.ImportPackage(package);

        Assert.NotNull(manager.FomodFor(mod));
        FileGroup group = Assert.Single(manager.GroupsFor(mod));
        Assert.Equal("manifest-choice", group.Id);
        Assert.Equal(new[] { "base.txt" },
            manager.FilesFor(mod).Select(file => file.Destination));
    }

    [Fact]
    public void SelectAllGroupsDeployEveryDeclaredOptionWithoutASelection()
    {
        const string xml = """
        <module>
          <name>Core files</name>
          <installSteps>
            <installStep name="Core">
              <group name="All" type="SelectAll">
                <plugin name="One">
                  <description>One</description>
                  <files><file source="a.txt" destination="a.txt"/></files>
                </plugin>
                <plugin name="Two">
                  <description>Two</description>
                  <files><file source="b.txt" destination="b.txt"/></files>
                </plugin>
              </group>
            </installStep>
          </installSteps>
        </module>
        """;

        ModManager manager = NewManager();
        var (mod, _) = manager.ImportPackage(Package("select-all",
            ("fomod/ModuleConfig.xml", xml),
            ("a.txt", "a"),
            ("b.txt", "b")));

        Assert.Equal(new[] { "a.txt", "b.txt" },
            manager.FilesFor(mod).Select(file => file.Destination).OrderBy(value => value));
    }

    [Fact]
    public void RequiredGroupsAcceptExactlyOneSelectedOption()
    {
        const string xml = """
        <module>
          <name>Pick one</name>
          <installSteps>
            <installStep name="Choice">
              <requiredGroup name="Pick">
                <plugin name="First">
                  <description>First</description>
                  <files><file source="first.txt" destination="first.txt"/></files>
                </plugin>
                <plugin name="Second">
                  <description>Second</description>
                  <files><file source="second.txt" destination="second.txt"/></files>
                </plugin>
              </requiredGroup>
            </installStep>
          </installSteps>
        </module>
        """;

        ModManager manager = NewManager();
        var (mod, _) = manager.ImportPackage(Package("exactly-one",
            ("fomod/ModuleConfig.xml", xml),
            ("first.txt", "1"),
            ("second.txt", "2")));
        IReadOnlyList<FileGroup> groups = manager.GroupsFor(mod);
        Assert.Equal(2, groups.Count);

        manager.SelectFileGroups(mod, groups.Select(group => group.Id).ToList());
        Assert.Throws<PackageException>(() => manager.FilesFor(mod));

        manager.SelectFileGroups(mod, new[] { groups[0].Id });
        Assert.Equal(new[] { "first.txt" },
            manager.FilesFor(mod).Select(file => file.Destination));
    }

    [Fact]
    public void FlagDependenciesOnlyDeployAnOptionWhenTheFlagIsProvided()
    {
        const string xml = """
        <module>
          <name>Flagged</name>
          <installSteps>
            <installStep name="Quality">
              <optionalGroup name="Texture">
                <plugin name="HD">
                  <description>HD pack</description>
                  <files><file source="hd.txt" destination="hd.txt"/></files>
                  <conditionFlags><flag name="quality">hd</flag></conditionFlags>
                </plugin>
              </optionalGroup>
              <optionalGroup name="Extra">
                <plugin name="Bonus">
                  <description>Needs HD</description>
                  <files><file source="bonus.txt" destination="bonus.txt"/></files>
                  <dependencies><flagDependency flag="quality" value="hd"/></dependencies>
                </plugin>
              </optionalGroup>
            </installStep>
          </installSteps>
        </module>
        """;

        ModManager manager = NewManager();
        var (mod, _) = manager.ImportPackage(Package("flag-dependency",
            ("fomod/ModuleConfig.xml", xml),
            ("hd.txt", "hd"),
            ("bonus.txt", "bonus")));
        IReadOnlyList<FileGroup> groups = manager.GroupsFor(mod);

        manager.SelectFileGroups(mod, new[] { groups[1].Id });
        Assert.Empty(manager.FilesFor(mod));

        manager.SelectFileGroups(mod, groups.Select(group => group.Id).ToList());
        Assert.Equal(new[] { "bonus.txt", "hd.txt" },
            manager.FilesFor(mod).Select(file => file.Destination).OrderBy(value => value));
    }

    [Fact]
    public void OptionsWithUnmetFileDependenciesAreNotOffered()
    {
        const string xml = """
        <module>
          <name>File rules</name>
          <installSteps>
            <installStep name="Compat">
              <optionalGroup name="Patches">
                <plugin name="Needs base">
                  <description>Requires the base archive</description>
                  <files><file source="patch.txt" destination="patch.txt"/></files>
                  <dependencies><fileDependency file="base.rpf" state="Active"/></dependencies>
                </plugin>
                <plugin name="Standalone">
                  <description>No requirement</description>
                  <files><file source="alone.txt" destination="alone.txt"/></files>
                </plugin>
              </optionalGroup>
            </installStep>
          </installSteps>
        </module>
        """;

        ModManager manager = NewManager();
        var (mod, _) = manager.ImportPackage(Package("file-dependency",
            ("fomod/ModuleConfig.xml", xml),
            ("patch.txt", "patch"),
            ("alone.txt", "alone")));

        FileGroup group = Assert.Single(manager.GroupsFor(mod));
        Assert.Contains("Standalone", group.Label);
        Assert.DoesNotContain(manager.FilesFor(mod), file => file.Destination == "patch.txt");
        Assert.Contains(manager.FomodNotesFor(mod), note =>
            note.Contains("dependency", StringComparison.OrdinalIgnoreCase));
    }

    private string Target()
    {
        string target = Path.Combine(_root, "target");
        Directory.CreateDirectory(target);
        return target;
    }

    private ModManager NewManager()
    {
        string data = Path.Combine(_root, "data");
        Directory.CreateDirectory(data);
        return new ModManager(
            new JsonStore<ModDatabase>(Path.Combine(data, "mods.json")),
            new JsonStore<HistoryDatabase>(Path.Combine(data, "history.json")),
            Path.Combine(_root, "mods"),
            Path.Combine(_root, "backups"));
    }

    private string Package(string stem, params (string Name, string Body)[] files)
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
