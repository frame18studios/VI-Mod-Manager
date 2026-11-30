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
/// Generated config values update only the keys a package owns. Unrelated keys survive a write,
/// existing files outside the merge bounds are replaced after backup, and unchanged syncs are no-ops.
/// </summary>
public sealed class ConfigMergeTests : IDisposable
{
    private readonly string _root;

    public ConfigMergeTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "vimm-config-merge-" + Guid.NewGuid().ToString("N"));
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
    public void MergeUpdatesOwnedKeysAndKeepsUnrelatedKeys()
    {
        string path = Path.Combine(_root, "existing.json");
        File.WriteAllText(path, """{"user":{"keep":true},"list":[1,2],"damage":0.5}""");
        JsonObject generated = Generated("""
        [
          {"key":"damage","type":"float","default":1.5},
          {"key":"debug","type":"bool","default":true}
        ]
        """, new Dictionary<string, string> { ["damage"] = "2.5" });

        ConfigMergeResult result = ConfigMerge.Merge(generated, path);

        Assert.True(result.Changed);
        Assert.Empty(result.Notes);
        Assert.True(result.Values["user"]!["keep"]!.GetValue<bool>());
        Assert.Equal(2, result.Values["list"]!.AsArray().Count);
        Assert.Equal(2.5, result.Values["damage"]!.GetValue<double>());
        Assert.True(result.Values["debug"]!.GetValue<bool>());
    }

    [Fact]
    public void MergeReportsNoChangeWhenOwnedValuesAlreadyMatch()
    {
        string path = Path.Combine(_root, "current.json");
        File.WriteAllText(path, """{"mode":"on","other":"keep"}""");
        JsonObject generated = Generated("""[{"key":"mode","type":"text","default":"on"}]""");

        ConfigMergeResult result = ConfigMerge.Merge(generated, path);

        Assert.False(result.Changed);
        Assert.Equal("keep", result.Values["other"]!.GetValue<string>());
    }

    [Fact]
    public void MergeFallsBackForConfigsOutsideItsReadBounds()
    {
        JsonObject generated = Generated("""[{"key":"mode","type":"text","default":"on"}]""");

        string invalid = Path.Combine(_root, "invalid.json");
        File.WriteAllText(invalid, "not json");
        ConfigMergeResult invalidResult = ConfigMerge.Merge(generated, invalid);
        Assert.Contains(invalidResult.Notes, note => note.Contains("valid JSON", StringComparison.Ordinal));
        Assert.False(invalidResult.Values.ContainsKey("other"));

        string oversized = Path.Combine(_root, "oversized.json");
        File.WriteAllText(oversized, new string('x', (int)ConfigMerge.MaxExistingBytes + 1));
        ConfigMergeResult largeResult = ConfigMerge.Merge(generated, oversized);
        Assert.Contains(largeResult.Notes, note => note.Contains("larger", StringComparison.Ordinal));

        string array = Path.Combine(_root, "array.json");
        File.WriteAllText(array, "[1,2,3]");
        ConfigMergeResult arrayResult = ConfigMerge.Merge(generated, array);
        Assert.Contains(arrayResult.Notes, note => note.Contains("not a JSON object", StringComparison.Ordinal));
    }

    [Fact]
    public void InstallMergesWithAnExistingConfigAndUnloadRestoresIt()
    {
        ModManager manager = NewManager();
        var (mod, _) = manager.ImportPackage(Package("merge-install", """
        {"id":"merge-install","name":"Merge Install","settings":[{"key":"mode","type":"text","default":"on"}],"config":{"file":"cfg.json"},"files":[{"source":"a.txt","destination":"a.txt"}]}
        """, ("a.txt", "payload")));

        string target = Path.Combine(_root, "merge-target");
        Directory.CreateDirectory(target);
        string configPath = Path.Combine(target, "cfg.json");
        string original = """{"other":{"nested":true},"mode":"old"}""";
        File.WriteAllText(configPath, original);

        manager.Install(mod, target);

        JsonObject written = JsonNode.Parse(File.ReadAllText(configPath))!.AsObject();
        Assert.True(written["other"]!["nested"]!.GetValue<bool>());
        Assert.Equal("on", written["mode"]!.GetValue<string>());

        manager.Uninstall(mod, target);
        Assert.Equal(original, File.ReadAllText(configPath));
    }

    [Fact]
    public void TwoPackagesSharingAConfigFileKeepEachOthersKeys()
    {
        ModManager manager = NewManager();
        var (first, _) = manager.ImportPackage(Package("config-first", """
        {"id":"config-first","name":"Config First","settings":[{"key":"alpha","type":"text","default":"a"}],"config":{"file":"shared.json"},"files":[{"source":"first.txt","destination":"first.txt"}]}
        """, ("first.txt", "one")));
        var (second, _) = manager.ImportPackage(Package("config-second", """
        {"id":"config-second","name":"Config Second","settings":[{"key":"beta","type":"text","default":"b"}],"config":{"file":"shared.json"},"files":[{"source":"second.txt","destination":"second.txt"}]}
        """, ("second.txt", "two")));

        string target = Path.Combine(_root, "shared-target");
        Directory.CreateDirectory(target);
        string configPath = Path.Combine(target, "shared.json");
        string original = """{"seed":1}""";
        File.WriteAllText(configPath, original);

        manager.Install(first, target);
        manager.Install(second, target);
        JsonObject both = JsonNode.Parse(File.ReadAllText(configPath))!.AsObject();
        Assert.Equal("a", both["alpha"]!.GetValue<string>());
        Assert.Equal("b", both["beta"]!.GetValue<string>());
        Assert.Equal(1, both["seed"]!.GetValue<int>());

        manager.Uninstall(second, target);
        JsonObject afterSecond = JsonNode.Parse(File.ReadAllText(configPath))!.AsObject();
        Assert.Equal("a", afterSecond["alpha"]!.GetValue<string>());
        Assert.False(afterSecond.ContainsKey("beta"));

        manager.Uninstall(first, target);
        Assert.Equal(original, File.ReadAllText(configPath));
    }

    [Fact]
    public void ApplyConfigSkipsWritesWhenNothingChanged()
    {
        ModManager manager = NewManager();
        var (mod, _) = manager.ImportPackage(Package("unchanged", """
        {"id":"unchanged","name":"Unchanged","settings":[{"key":"mode","type":"text","default":"on"}],"config":{"file":"cfg.json"},"files":[{"source":"a.txt","destination":"a.txt"}]}
        """, ("a.txt", "payload")));

        string target = Path.Combine(_root, "unchanged-target");
        Directory.CreateDirectory(target);
        manager.Install(mod, target);
        InstalledFile before = Assert.Single(mod.InstalledFiles, file => file.Kind == "config");
        string configPath = Path.Combine(target, "cfg.json");
        string body = File.ReadAllText(configPath);

        Assert.Equal(before.Destination, manager.ApplyConfig(mod, target));

        Assert.Same(before, Assert.Single(mod.InstalledFiles, file => file.Kind == "config"));
        Assert.Null(before.TransactionBackup);
        Assert.Equal(body, File.ReadAllText(configPath));

        manager.SaveConfig(mod, new Dictionary<string, string> { ["mode"] = "changed" });
        manager.ApplyConfig(mod, target);
        Assert.Equal("changed", JsonNode.Parse(File.ReadAllText(configPath))!["mode"]!.GetValue<string>());
    }

    [Fact]
    public void ApplyConfigPreservesUnknownKeysAfterAnExternalEdit()
    {
        ModManager manager = NewManager();
        var (mod, _) = manager.ImportPackage(Package("external-edit", """
        {"id":"external-edit","name":"External Edit","settings":[{"key":"mode","type":"text","default":"on"}],"config":{"file":"cfg.json"},"files":[{"source":"a.txt","destination":"a.txt"}]}
        """, ("a.txt", "payload")));

        string target = Path.Combine(_root, "external-target");
        Directory.CreateDirectory(target);
        manager.Install(mod, target);
        string configPath = Path.Combine(target, "cfg.json");
        File.WriteAllText(configPath, """{"mode":"edited elsewhere","extra":7}""");

        manager.SaveConfig(mod, new Dictionary<string, string> { ["mode"] = "synced" });
        manager.ApplyConfig(mod, target);

        JsonObject written = JsonNode.Parse(File.ReadAllText(configPath))!.AsObject();
        Assert.Equal("synced", written["mode"]!.GetValue<string>());
        Assert.Equal(7, written["extra"]!.GetValue<int>());
    }

    private static JsonObject Generated(string schema, IReadOnlyDictionary<string, string>? values = null) =>
        ModConfig.BuildValues(
            ModConfig.ParseSchema(JsonNode.Parse(schema)),
            values ?? new Dictionary<string, string>(StringComparer.Ordinal));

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

    private string Package(string stem, string? manifest, params (string Name, string Body)[] files)
    {
        string path = Path.Combine(_root, stem + ".zip");
        using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
        if (manifest is not null)
        {
            using var writer = new StreamWriter(
                archive.CreateEntry(Packages.ManifestFileName).Open(), new UTF8Encoding(false));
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
