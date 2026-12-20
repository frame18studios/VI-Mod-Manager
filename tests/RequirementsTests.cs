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

/// <summary>Coverage for advisory dependency and version declarations read from manifests.</summary>
public sealed class RequirementsTests : IDisposable
{
    private readonly string _root;

    public RequirementsTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "vimm-req-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Best effort.
        }
    }

    [Fact]
    public void ParsesArraysMappingsAndVersionDeclarations()
    {
        var manifest = JsonNode.Parse("""
            {
              "requires": [
                "Base Pack >= 1.2",
                { "id": "Optional Extra", "version": "<= 2.0", "optional": true }
              ],
              "dependencies": { "Extra": ">= 3.0" },
              "manager_version": ">= 0.4",
              "game_version": { "min": "1.0", "max": "1.5" }
            }
            """)!.AsObject();

        List<PackageRequirement> requirements = ManifestRequirements.Parse(manifest);

        PackageRequirement basePack = Assert.Single(requirements, item => item.Name == "Base Pack");
        Assert.Equal(">= 1.2", basePack.Constraint);
        Assert.Equal("1.2", basePack.MinVersion);

        PackageRequirement optional = Assert.Single(requirements, item => item.Name == "Optional Extra");
        Assert.True(optional.Optional);
        Assert.Equal("2.0", optional.MaxVersion);

        PackageRequirement extra = Assert.Single(requirements, item => item.Name == "Extra");
        Assert.Equal("3.0", extra.MinVersion);

        PackageRequirement manager = Assert.Single(requirements, item => item.Kind == "manager");
        Assert.Equal("0.4", manager.MinVersion);

        PackageRequirement game = Assert.Single(requirements, item => item.Kind == "game");
        Assert.Equal(">= 1.0, <= 1.5", game.Constraint);
    }

    [Fact]
    public void ParsesHttpsSourceLinksAndValidHashesOnly()
    {
        const string hash = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";
        var manifest = JsonNode.Parse($$"""
            {
              "requires": [
                { "id": "Base", "url": "https://example.com/base.zip", "sha256": "{{hash}}" },
                { "id": "Plain", "url": "http://example.com/plain.zip", "sha256": "not-a-hash" }
              ]
            }
            """)!.AsObject();

        List<PackageRequirement> requirements = ManifestRequirements.Parse(manifest);

        PackageRequirement basePack = Assert.Single(requirements, item => item.Name == "Base");
        Assert.Equal("https://example.com/base.zip", basePack.SourceUrl);
        Assert.Equal(hash, basePack.Sha256);

        PackageRequirement plain = Assert.Single(requirements, item => item.Name == "Plain");
        Assert.Equal("", plain.SourceUrl);
        Assert.Equal("", plain.Sha256);
    }

    [Fact]
    public void WarningsFlagMissingDisabledAndWrongVersions()
    {
        var mod = new ModRecord { Name = "Main", Version = "1.0" };
        var library = new List<ModRecord>
        {
            new() { Name = "Base Pack", Version = "1.0", Installed = true, Enabled = true },
            new() { Name = "Disabled Pack", Version = "2.0", Installed = true, Enabled = false },
            new() { Name = "Not Deployed", Version = "3.0", Installed = false, Enabled = true },
        };
        var manifest = JsonNode.Parse("""
            {
              "requires": [
                "Base Pack >= 1.2",
                "Disabled Pack",
                "Not Deployed",
                "Ghost Pack",
                { "id": "Soft Pack", "optional": true }
              ],
              "manager_version": ">= 0.5",
              "game_version": "1.0"
            }
            """)!.AsObject();

        var warnings = ManifestRequirements.Warnings(manifest, mod, library);

        Assert.Contains(warnings, warning => warning.Contains("deployed version is 1.0", StringComparison.Ordinal));
        Assert.Contains(warnings, warning => warning.Contains("is disabled", StringComparison.Ordinal));
        Assert.Contains(warnings, warning => warning.Contains("not deployed", StringComparison.Ordinal));
        Assert.Contains(warnings, warning => warning.Contains("not in this library", StringComparison.Ordinal));
        Assert.DoesNotContain(warnings, warning => warning.Contains("Needs VI Mod Manager", StringComparison.Ordinal));
        Assert.Contains(warnings, warning => warning.Contains("does not verify game versions", StringComparison.Ordinal));
        Assert.DoesNotContain(warnings, warning => warning.Contains("Soft Pack", StringComparison.Ordinal));
    }

    [Fact]
    public void BuildPlanSurfacesRequirementWarningsWithoutBlocking()
    {
        ModManager manager = NewManager();
        string manifest = """
            {
              "id": "needs",
              "name": "Needs Things",
              "version": "1.0",
              "requires": ["Ghost Pack >= 2.0"],
              "manager_version": ">= 0.5",
              "files": [ { "source": "payload.bin", "destination": "payload.bin" } ]
            }
            """;
        var (mod, _) = manager.ImportPackage(Package("needs", manifest, ("payload.bin", "payload")));

        DeploymentPlan plan = manager.BuildPlan(mod, Target());

        Assert.True(plan.CanDeploy);
        Assert.Contains(plan.Warnings, warning => warning.Contains("Ghost Pack", StringComparison.Ordinal));
        Assert.DoesNotContain(plan.Warnings, warning => warning.Contains("VI Mod Manager", StringComparison.Ordinal));
        Assert.Equal(2, Assert.Single(manager.ListMods()).Requirements.Count);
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

    private string Target()
    {
        string target = Path.Combine(_root, "target");
        Directory.CreateDirectory(target);
        return target;
    }

    private string Package(string name, string manifest, params (string Entry, string Body)[] files)
    {
        string path = Path.Combine(_root, name + ".zip");
        using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
        using (var writer = new StreamWriter(archive.CreateEntry(Packages.ManifestFileName).Open(), new UTF8Encoding(false)))
        {
            writer.Write(manifest);
        }

        foreach ((string entry, string body) in files)
        {
            using var writer = new StreamWriter(archive.CreateEntry(entry).Open(), new UTF8Encoding(false));
            writer.Write(body);
        }

        return path;
    }
}
