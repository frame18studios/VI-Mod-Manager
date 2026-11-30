using System;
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
/// Manifest patches set only the keys they declare. Comments, unrelated keys and sibling elements
/// survive, unload restores the original bytes through the normal backup chain, and a file that
/// cannot be patched fails the install instead of being overwritten.
/// </summary>
public sealed class TextPatchTests : IDisposable
{
    private readonly string _root;

    public TextPatchTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "vimm-patch-" + Guid.NewGuid().ToString("N"));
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
    public void IniPatchKeepsCommentsAndOtherKeysAndUnloadRestores()
    {
        const string original = """
        ; engine settings
        [Graphics]
        Quality=1
        [Audio]
        Volume=5
        """;

        ModManager manager = NewManager();
        var (mod, _) = manager.ImportPackage(Package("ini-patch", """
        {
          "id": "ini-patch",
          "name": "INI Patch",
          "files": [ { "source": "readme.txt", "destination": "readme.txt" } ],
          "patches": [
            { "file": "settings.ini", "set": { "Graphics.Quality": "2", "Graphics.NewKey": "on" } }
          ]
        }
        """, ("readme.txt", "hello")));

        string target = Target();
        string path = Path.Combine(target, "settings.ini");
        File.WriteAllText(path, original);

        manager.Install(mod, target);
        string patched = File.ReadAllText(path);
        Assert.Contains("; engine settings", patched);
        Assert.Contains("Quality=2", patched);
        Assert.Contains("NewKey=on", patched);
        Assert.Contains("Volume=5", patched);

        manager.Uninstall(mod, target);
        Assert.Equal(original, File.ReadAllText(path));
    }

    [Fact]
    public void JsonPatchCreatesNestedKeysAndKeepsEverythingElse()
    {
        ModManager manager = NewManager();
        var (mod, _) = manager.ImportPackage(Package("json-patch", """
        {
          "id": "json-patch",
          "name": "JSON Patch",
          "files": [ { "source": "readme.txt", "destination": "readme.txt" } ],
          "patches": [
            { "file": "app.json", "set": { "user.theme": "dark", "engine.maxFps": 120 } }
          ]
        }
        """, ("readme.txt", "hello")));

        string target = Target();
        string path = Path.Combine(target, "app.json");
        const string original = """{"user":{"keep":true},"mode":"old"}""";
        File.WriteAllText(path, original);

        manager.Install(mod, target);
        JsonObject patched = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        Assert.Equal("dark", patched["user"]!["theme"]!.GetValue<string>());
        Assert.True(patched["user"]!["keep"]!.GetValue<bool>());
        Assert.Equal(120, patched["engine"]!["maxFps"]!.GetValue<int>());
        Assert.Equal("old", patched["mode"]!.GetValue<string>());

        manager.Uninstall(mod, target);
        Assert.Equal(original, File.ReadAllText(path));
    }

    [Fact]
    public void XmlPatchSetsOneElementAndKeepsItsSiblings()
    {
        ModManager manager = NewManager();
        var (mod, _) = manager.ImportPackage(Package("xml-patch", """
        {
          "id": "xml-patch",
          "name": "XML Patch",
          "files": [ { "source": "readme.txt", "destination": "readme.txt" } ],
          "patches": [
            { "file": "config.xml", "set": { "config/graphics/quality": "2" } }
          ]
        }
        """, ("readme.txt", "hello")));

        string target = Target();
        string path = Path.Combine(target, "config.xml");
        const string original = "<config><graphics><quality>1</quality><vsync>on</vsync></graphics></config>";
        File.WriteAllText(path, original);

        manager.Install(mod, target);
        string patched = File.ReadAllText(path);
        Assert.Contains("<quality>2</quality>", patched);
        Assert.Contains("<vsync>on</vsync>", patched);

        manager.Uninstall(mod, target);
        Assert.Equal(original, File.ReadAllText(path));
    }

    [Fact]
    public void AnUnparseableTargetAbortsTheInstallBeforeAnyPayloadIsWritten()
    {
        ModManager manager = NewManager();
        var (mod, _) = manager.ImportPackage(Package("broken-patch", """
        {
          "id": "broken-patch",
          "name": "Broken Patch",
          "files": [ { "source": "readme.txt", "destination": "readme.txt" } ],
          "patches": [ { "file": "broken.json", "set": { "mode": "on" } } ]
        }
        """, ("readme.txt", "hello")));

        string target = Target();
        string path = Path.Combine(target, "broken.json");
        const string original = "not json";
        File.WriteAllText(path, original);

        Assert.Throws<PackageException>(() => manager.Install(mod, target));
        Assert.Equal(original, File.ReadAllText(path));
        Assert.False(File.Exists(Path.Combine(target, "readme.txt")));
        Assert.False(mod.Installed);
    }

    [Fact]
    public void AnUnsupportedPatchExtensionIsRejected()
    {
        ModManager manager = NewManager();
        var (mod, _) = manager.ImportPackage(Package("txt-patch", """
        {
          "id": "txt-patch",
          "name": "TXT Patch",
          "files": [ { "source": "readme.txt", "destination": "readme.txt" } ],
          "patches": [ { "file": "notes.txt", "set": { "mode": "on" } } ]
        }
        """, ("readme.txt", "hello")));

        string target = Target();
        PackageException exception = Assert.Throws<PackageException>(() => manager.Install(mod, target));
        Assert.Contains(".json", exception.Message, StringComparison.OrdinalIgnoreCase);
        Assert.False(File.Exists(Path.Combine(target, "notes.txt")));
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

    private string Package(string stem, string manifest, params (string Name, string Body)[] files)
    {
        string path = Path.Combine(_root, stem + ".zip");
        using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
        using (var writer = new StreamWriter(
                   archive.CreateEntry(Packages.ManifestFileName).Open(), new UTF8Encoding(false)))
        {
            writer.Write(manifest);
        }

        foreach (var (name, body) in files)
        {
            using var writer = new StreamWriter(
                archive.CreateEntry(name).Open(), new UTF8Encoding(false));
            writer.Write(body);
        }

        return path;
    }
}
