using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using ViModManager.Core;
using ViModManager.Models;
using Xunit;

namespace ViModManager.Tests;

/// <summary>
/// Conditional variants, safe FOMOD previewing, manifest linting and per-file conflict overrides.
/// No package bytes are inspected beyond the declared manifest and FOMOD XML.
/// </summary>
public sealed class ConditionalInstallTests : IDisposable
{
    private readonly string _root;

    public ConditionalInstallTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "vimm-conditional-" + Guid.NewGuid().ToString("N"));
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
    public void FileGroupsUseDefaultsUntilAnExplicitSelectionIsGiven()
    {
        JsonObject manifest = Manifest("""
        {
          "name": "Variants",
          "files": [ { "source": "base.txt", "destination": "base.txt" } ],
          "file_groups": [
            { "id": "low", "label": "Low", "default": true,
              "files": [ { "source": "low.txt", "destination": "tex.png" } ] },
            { "id": "high", "label": "High",
              "files": [ { "source": "high.txt", "destination": "tex.png" } ] }
          ]
        }
        """);

        IReadOnlyList<FileGroup> groups = ConditionalFiles.Parse(manifest);
        Assert.Equal(new[] { "low", "high" }, groups.Select(group => group.Id));
        Assert.Equal(new[] { "low" }, ConditionalFiles.DefaultSelection(manifest));
        Assert.Equal(new[] { "base.txt", "tex.png" },
            ConditionalFiles.Files(manifest, null).Select(file => file.Destination));
        Assert.Contains(ConditionalFiles.Files(manifest, new[] { "high" }),
            file => file.Source == "high.txt" && file.Destination == "tex.png");
    }

    [Fact]
    public void ExplicitNoVariantSelectionIsNotTreatedAsTheManifestDefault()
    {
        ModManager manager = NewManager();
        string package = Package("no-variant", """
        {
          "id": "no-variant",
          "name": "No Variant",
          "files": [ { "source": "base.txt", "destination": "base.txt" } ],
          "file_groups": [
            { "id": "extra", "default": true,
              "files": [ { "source": "extra.txt", "destination": "extra.txt" } ] }
          ]
        }
        """, ("base.txt", "base"), ("extra.txt", "extra"));
        var (mod, _) = manager.ImportPackage(package);

        Assert.Equal(2, manager.FilesFor(mod).Count);
        manager.SelectFileGroups(mod, Array.Empty<string>());
        Assert.Equal(new[] { "base.txt" }, manager.FilesFor(mod).Select(file => file.Destination));

        ModpackDocument document = manager.BuildModpack("No variants", null);
        Assert.False(Assert.Single(document.Entries).UseDefaultGroups);
        ModpackBundles.Write(Path.Combine(_root, "none.vmmpack"), document);
        ModpackDocument roundTrip = ModpackBundles.Read(Path.Combine(_root, "none.vmmpack"));
        Assert.False(Assert.Single(roundTrip.Entries).UseDefaultGroups);
    }

    [Fact]
    public void FileGroupsRejectUnsafeIdsAndCollidingSelections()
    {
        JsonObject badId = Manifest("""
        { "file_groups": [ { "id": "../escape",
            "files": [ { "source": "a.txt", "destination": "a.txt" } ] } ] }
        """);
        Assert.Throws<PackageException>(() => ConditionalFiles.Parse(badId));

        JsonObject collision = Manifest("""
        {
          "files": [ { "source": "base.txt", "destination": "shared.txt" } ],
          "file_groups": [
            { "id": "one", "files": [ { "source": "one.txt", "destination": "shared.txt" } ] }
          ]
        }
        """);
        Assert.Throws<PackageException>(() => ConditionalFiles.Files(collision, new[] { "one" }));
    }

    [Fact]
    public void FomodPreviewReadsOptionsAndRejectsDtds()
    {
        const string xml = """
        <?xml version="1.0" encoding="utf-8"?>
        <module>
          <name>Texture installer</name>
          <installSteps>
            <installStep name="Resolution">
              <optionalGroup name="Textures">
                <plugin name="2K"><description>2K textures</description></plugin>
                <plugin name="4K"><description>4K textures</description></plugin>
              </optionalGroup>
            </installStep>
          </installSteps>
        </module>
        """;

        FomodModule module = FomodParser.Read(xml);
        Assert.Equal("Texture installer", module.Name);
        FomodOption option = Assert.Single(module.Steps, step => step.Name == "Resolution")
            .Groups.Single().Options.First();
        Assert.Equal("2K", option.Name);
        Assert.Equal("2K textures", option.Description);

        const string withDtd = """
        <!DOCTYPE module [ <!ENTITY xxe SYSTEM "file:///secret.txt"> ]>
        <module><name>&xxe;</name></module>
        """;
        Assert.Throws<PackageException>(() => FomodParser.Read(withDtd));
    }

    [Fact]
    public void ManifestLinterFindsBadSettingsDependenciesAndGroups()
    {
        JsonObject manifest = Manifest("""
        {
          "name": "",
          "requires": [ { "version": ">=1" } ],
          "settings": [
            { "key": "quality", "type": "choice", "options": [] },
            { "key": "quality", "type": "float", "min": 9, "max": 2 }
          ],
          "files": [
            { "source": "a.txt", "destination": "same.txt" },
            { "source": "b.txt", "destination": "same.txt" }
          ],
          "file_groups": [
            { "id": "extra", "files": [ { "source": "c.txt", "destination": "extra.txt" } ] }
          ]
        }
        """);

        var issues = ManifestLinter.Lint(manifest);
        Assert.True(ManifestLinter.HasErrors(issues));
        Assert.Contains(issues, issue => issue.Field == "name");
        Assert.Contains(issues, issue => issue.Field == "settings" && issue.Message.Contains("choice"));
        Assert.Contains(issues, issue => issue.Field == "settings" && issue.Message.Contains("min"));
        Assert.Contains(issues, issue => issue.Field == "files");
        Assert.Contains(issues, issue => issue.Field == "requires");
    }

    [Fact]
    public void CleanManifestHasNoLintErrors()
    {
        JsonObject manifest = Manifest("""
        {
          "id": "clean",
          "name": "Clean",
          "settings": [ { "key": "level", "type": "int", "min": 1, "max": 5, "default": 2 } ],
          "files": [ { "source": "a.txt", "destination": "a.txt" } ],
          "file_groups": [
            { "id": "low", "files": [ { "source": "low.txt", "destination": "tex.png" } ] },
            { "id": "high", "files": [ { "source": "high.txt", "destination": "tex.png" } ] }
          ]
        }
        """);

        Assert.Empty(ManifestLinter.Lint(manifest));
    }

    [Fact]
    public void PerFileOverridePinsTheLowerPriorityPackageAndPersists()
    {
        ModManager manager = NewManager();
        var (first, _) = manager.ImportPackage(Shared("override-first", "A"));
        var (second, _) = manager.ImportPackage(Shared("override-second", "B"));

        ConflictNode automatic = Assert.Single(manager.ConflictTree());
        Assert.Equal(second.Id, automatic.WinnerId);

        manager.SetFileOverride("shared.bin", first.Id);
        ConflictNode pinned = Assert.Single(manager.ConflictTree());
        Assert.True(pinned.IsOverridden);
        Assert.Equal(first.Id, pinned.WinnerId);
        Assert.Empty(manager.FilesFor(second));
        Assert.Single(manager.FilesFor(first));

        // The setting survives a fresh store, which is what the next app launch reads.
        ModManager reloaded = NewManager();
        Assert.Equal(first.Id, Assert.Single(reloaded.ConflictTree()).WinnerId);
        reloaded.ClearFileOverride("shared.bin");
        Assert.Equal(second.Id, Assert.Single(reloaded.ConflictTree()).WinnerId);
    }

    [Fact]
    public void DeploymentHonoursThePerFileWinnerAndLeavesTheOtherPackageInert()
    {
        ModManager manager = NewManager();
        string target = Target();
        var (first, _) = manager.ImportPackage(Shared("deploy-first", "A"));
        var (second, _) = manager.ImportPackage(Shared("deploy-second", "B"));

        manager.SetFileOverride("shared.bin", first.Id);
        Assert.Empty(manager.BuildPlan(second, target).Entries);
        Assert.Single(manager.BuildPlan(first, target).Entries);

        manager.Install(first, target);
        Assert.Equal("A", File.ReadAllText(Path.Combine(target, "shared.bin")));
        int written = manager.Install(second, target);
        Assert.Equal(0, written);
        Assert.Equal("A", File.ReadAllText(Path.Combine(target, "shared.bin")));
    }

    [Fact]
    public void ModpackCarriesVariantChoicesAndPerFileOverrides()
    {
        ModManager manager = NewManager();
        string package = Package("variant-pack", """
        {
          "id": "variant-pack",
          "name": "Variant Pack",
          "files": [ { "source": "base.txt", "destination": "shared.bin" } ],
          "file_groups": [
            { "id": "low", "files": [ { "source": "a.txt", "destination": "tex.png" } ] },
            { "id": "high", "files": [ { "source": "b.txt", "destination": "tex.png" } ] }
          ]
        }
        """, ("base.txt", "base"), ("a.txt", "a"), ("b.txt", "b"));
        var (mod, _) = manager.ImportPackage(package);
        var (other, _) = manager.ImportPackage(Shared("variant-other", "other"));

        manager.SelectFileGroups(mod, new[] { "high" });
        manager.SetFileOverride("shared.bin", other.Id);

        ModpackDocument document = manager.BuildModpack("Shared", null);
        Assert.Equal(new[] { "high" }, Assert.Single(document.Entries, entry => entry.Id == mod.Id).SelectedGroups);
        Assert.Contains(document.FileOverrides,
            shared => shared.Destination == "shared.bin" && shared.Winner == other.Name);

        string path = Path.Combine(_root, "setup.vmmpack");
        ModpackBundles.Write(path, document);
        ModpackDocument roundTrip = ModpackBundles.Read(path);
        Assert.Equal(document.FileOverrides.Count, roundTrip.FileOverrides.Count);

        ModpackApplyResult result = manager.ApplyModpack(roundTrip);
        Assert.Empty(result.Missing);
        Assert.Equal(new[] { "high" }, manager.Get(mod.Id)!.SelectedFileGroups);
        Assert.Equal(other.Id, manager.ConflictTree().Single(node => node.Destination == "shared.bin").WinnerId);
    }

    private static JsonObject Manifest(string json) => JsonNode.Parse(json)!.AsObject();

    private string Shared(string id, string body) => Package(id, $$"""
    {
      "id": "{{id}}",
      "name": "{{id}}",
      "files": [ { "source": "payload.bin", "destination": "shared.bin" } ]
    }
    """, ("payload.bin", body));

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

    private string Package(string stem, string? manifest, params (string Name, string Body)[] files)
    {
        string path = Path.Combine(_root, stem + ".zip");
        using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
        if (manifest is not null)
        {
            using var writer = new StreamWriter(archive.CreateEntry(Packages.ManifestFileName).Open());
            writer.Write(manifest);
        }

        foreach (var (name, body) in files)
        {
            using var writer = new StreamWriter(archive.CreateEntry(name).Open());
            writer.Write(body);
        }

        return path;
    }
}
