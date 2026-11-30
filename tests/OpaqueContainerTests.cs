using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using ViModManager.Core;
using ViModManager.Models;
using Xunit;

namespace ViModManager.Tests;

/// <summary>
/// Declarative, IP-safe interoperability. Custom adapters are data-only extension labels, and
/// container support stops at whole-file inventory. No archive is opened here.
/// </summary>
public sealed class OpaqueContainerTests : IDisposable
{
    private readonly string _root;

    public OpaqueContainerTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "vimm-opaque-" + Guid.NewGuid().ToString("N"));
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
    public void BuiltInAndCustomRulesInventoryWholeFilesOnly()
    {
        string adapters = Folder("adapters");
        string target = Folder("target");
        File.WriteAllText(Path.Combine(adapters, "custom.vmmadapter.json"), """
        {
          "id": "custom-archive",
          "name": "Custom archive",
          "extensions": [ ".foo", ".BAR" ],
          "note": "Opaque only."
        }
        """);
        File.WriteAllText(Path.Combine(target, "a.rpf"), "not parsed");
        File.WriteAllText(Path.Combine(target, "b.rpf9"), "not parsed either");
        Directory.CreateDirectory(Path.Combine(target, "nested"));
        File.WriteAllText(Path.Combine(target, "nested", "c.FOO"), "opaque bytes");
        File.WriteAllText(Path.Combine(target, "readme.txt"), "not registered");

        OpaqueAdapterCatalog catalog = OpaqueContainers.LoadAdapters(adapters);
        Assert.Empty(catalog.Errors);
        Assert.Equal(2, catalog.Adapters.Count);
        OpaqueAdapter custom = catalog.Adapters.Single(adapter => adapter.Id == "custom-archive");
        Assert.Equal(new[] { ".foo", ".bar" }, custom.Extensions);

        OpaqueContainerScan scan = OpaqueContainers.Scan(target, adapters);
        Assert.Equal(Path.GetFullPath(target), scan.Path);
        Assert.Equal(new[] { "a.rpf", "b.rpf9", "nested/c.FOO" },
            scan.Files.Select(file => file.RelativePath));
        Assert.Equal("rpf-container", scan.Files[0].AdapterId);
        Assert.Equal("custom-archive", scan.Files[2].AdapterId);
        Assert.Contains("3 registered opaque container(s)", scan.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(scan.Files, file => file.RelativePath == "readme.txt");
    }

    [Fact]
    public void UnsafeDescriptorsAreSkippedWithoutAddingRules()
    {
        string adapters = Folder("adapters");
        File.WriteAllText(Path.Combine(adapters, "01-command.vmmadapter.json"), """
        { "id": "one", "name": "One", "extensions": [ ".one" ], "command": "calc.exe" }
        """);
        File.WriteAllText(Path.Combine(adapters, "02-traversal.vmmadapter.json"), """
        { "id": "two", "name": "Two", "extensions": [ "../escape" ] }
        """);
        File.WriteAllText(Path.Combine(adapters, "03-duplicate.vmmadapter.json"), """
        { "id": "three", "name": "Three", "extensions": [ ".rpf" ] }
        """);
        File.WriteAllText(Path.Combine(adapters, "04-id.vmmadapter.json"), """
        { "id": "bad id", "name": "Four", "extensions": [ ".four" ] }
        """);
        File.WriteAllText(Path.Combine(adapters, "05-large.vmmadapter.json"),
            """{ "id": "five", "name": "Five", "extensions": [ ".five" ] }""" + new string(' ', 70_000));

        OpaqueAdapterCatalog catalog = OpaqueContainers.LoadAdapters(adapters);

        Assert.Single(catalog.Adapters);
        Assert.Equal(5, catalog.Errors.Count);
        Assert.Contains(catalog.Errors, error => error.Contains("unsupported field 'command'", StringComparison.Ordinal));
        Assert.Contains(catalog.Errors, error => error.Contains("not a safe file extension", StringComparison.Ordinal));
        Assert.Contains(catalog.Errors, error => error.Contains("already registered", StringComparison.Ordinal));
        Assert.Contains(catalog.Errors, error => error.Contains("must be a short token", StringComparison.Ordinal));
        Assert.Contains(catalog.Errors, error => error.Contains("too large", StringComparison.Ordinal));

        OpaqueContainerScan missing = OpaqueContainers.Scan(Path.Combine(_root, "missing"), adapters);
        Assert.Equal("", missing.Path);
        Assert.Empty(missing.Files);
        Assert.Contains("Choose an existing target folder", missing.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ExportWritesPathsAndSizesButNoContainerBytes()
    {
        string target = Folder("target");
        File.WriteAllText(Path.Combine(target, "private.rpf"), "SECRET_PAYLOAD_BYTES");
        OpaqueContainerScan scan = OpaqueContainers.Scan(target, null);

        string output = Path.Combine(_root, "inventory.json");
        string saved = OpaqueContainers.Export(output, scan);
        string json = File.ReadAllText(saved);

        Assert.Equal(output, saved);
        Assert.DoesNotContain("SECRET_PAYLOAD_BYTES", json, StringComparison.Ordinal);
        using JsonDocument document = JsonDocument.Parse(json);
        JsonElement root = document.RootElement;
        Assert.Equal(1, root.GetProperty("Version").GetInt32());
        Assert.Equal(Path.GetFullPath(target), root.GetProperty("Root").GetString());
        Assert.Equal("private.rpf", root.GetProperty("Files")[0].GetProperty("RelativePath").GetString());
        Assert.Equal("rpf-container", root.GetProperty("Files")[0].GetProperty("AdapterId").GetString());
        Assert.True(root.GetProperty("Files")[0].GetProperty("Bytes").GetInt64() > 0);

        Assert.Throws<PackageException>(() =>
            OpaqueContainers.Export(Path.Combine(_root, "inventory.txt"), scan));
        Assert.Throws<PackageException>(() =>
            OpaqueContainers.Export(Path.Combine(_root, "empty.json"),
                new OpaqueContainerScan("", scan.Adapters, scan.Files, scan.Errors, scan.Message)));
    }

    [Fact]
    public void WorkspaceSurfaceExposesTheSameReadOnlyInventory()
    {
        string adapters = Folder("adapters");
        string target = Folder("target");
        File.WriteAllText(Path.Combine(target, "x.rpf9"), "");
        var manager = new ModManager(
            new JsonStore<ModDatabase>(Path.Combine(_root, "mods.json")),
            new JsonStore<HistoryDatabase>(Path.Combine(_root, "history.json")),
            Path.Combine(_root, "mods"),
            Path.Combine(_root, "backups"));
        var workspace = new WorkspaceServices(manager, null, adapters);

        Assert.Equal(adapters, workspace.Deployment.OpaqueAdaptersDir);
        Assert.Single(workspace.Deployment.LoadOpaqueAdapters().Adapters);
        OpaqueContainerScan scan = workspace.Deployment.ScanOpaqueContainers(target);
        Assert.Single(scan.Files);
        Assert.Equal("x.rpf9", scan.Files[0].RelativePath);
    }

    private string Folder(string name)
    {
        string path = Path.Combine(_root, name);
        Directory.CreateDirectory(path);
        return path;
    }
}
