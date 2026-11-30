using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;
using ViModManager.Core;
using ViModManager.Models;
using Xunit;

namespace ViModManager.Tests;

/// <summary>
/// Replacing a package keeps its load-order slot, enabled state and saved values, deploys the new
/// bytes in one step, and leaves the old package untouched when the new archive is unusable.
/// </summary>
public sealed class PackageReplaceTests : IDisposable
{
    private readonly string _root;

    public PackageReplaceTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "vimm-replace-" + Guid.NewGuid().ToString("N"));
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
    public void ReplacementKeepsSettingsAndDeploysTheNewBytes()
    {
        ModManager manager = NewManager();
        var (original, _) = manager.ImportPackage(Package("v1", "first"));
        string target = Target();
        manager.Install(original, target);
        manager.SaveConfig(original, new Dictionary<string, string> { ["mode"] = "custom" });
        manager.Toggle(original, false);
        string oldPackage = Path.Combine(manager.ModsDir, original.Package);

        ModRecord replacement = manager.ReplacePackage(original, Package("v2", "second"), target);

        Assert.NotEqual(original.Id, replacement.Id);
        Assert.Null(manager.Get(original.Id));
        Assert.False(File.Exists(oldPackage));
        Assert.Equal("second", File.ReadAllText(Path.Combine(target, "a.txt")));
        Assert.False(replacement.Enabled);
        Assert.True(replacement.Installed);
        Assert.Equal("custom", replacement.Config["mode"]);
        Assert.Equal(original.Priority, replacement.Priority);
    }

    [Fact]
    public void AFailedImportLeavesTheOldPackageDeployed()
    {
        ModManager manager = NewManager();
        var (original, _) = manager.ImportPackage(Package("v1", "first"));
        string target = Target();
        manager.Install(original, target);

        Assert.Throws<PackageException>(() =>
            manager.ReplacePackage(original, Path.Combine(_root, "missing.zip"), target));

        Assert.True(original.Installed);
        Assert.NotNull(manager.Get(original.Id));
        Assert.Equal("first", File.ReadAllText(Path.Combine(target, "a.txt")));
    }

    [Fact]
    public void AnUndeployedPackageIsSwappedWithoutTouchingTheTarget()
    {
        ModManager manager = NewManager();
        var (original, _) = manager.ImportPackage(Package("v1", "first"));
        string target = Target();

        ModRecord replacement = manager.ReplacePackage(original, Package("v2", "second"));

        Assert.False(replacement.Installed);
        Assert.Null(manager.Get(original.Id));
        Assert.Empty(Directory.GetFiles(target, "*", SearchOption.AllDirectories));
    }

    private string Target()
    {
        string target = Path.Combine(_root, "target-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(target);
        return target;
    }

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

    private string Package(string stem, string payload)
    {
        string manifest = """
        {
          "id": "replace-me",
          "name": "Replace Me",
          "version": "1.0.0",
          "settings": [ { "key": "mode", "type": "text", "default": "on" } ],
          "files": [ { "source": "a.txt", "destination": "a.txt" } ]
        }
        """;

        string path = Path.Combine(_root, stem + ".zip");
        using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
        using (var writer = new StreamWriter(
                   archive.CreateEntry(Packages.ManifestFileName).Open(), new UTF8Encoding(false)))
        {
            writer.Write(manifest);
        }

        using (var writer = new StreamWriter(
                   archive.CreateEntry("a.txt").Open(), new UTF8Encoding(false)))
        {
            writer.Write(payload);
        }

        return path;
    }
}
