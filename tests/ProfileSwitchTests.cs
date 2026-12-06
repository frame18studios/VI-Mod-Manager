using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using ViModManager.Core;
using ViModManager.Models;
using Xunit;

namespace ViModManager.Tests;

/// <summary>Profile switch reconciles only differences, and the pre-deploy plan reports impact.</summary>
public sealed class ProfileSwitchTests : IDisposable
{
    private readonly string _root;

    public ProfileSwitchTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "vimm-switch-" + Guid.NewGuid().ToString("N"));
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
            // best-effort temp cleanup
        }
    }

    [Fact]
    public void SwitchingProfileUnloadsDisabledAndDeploysEnabled()
    {
        var (manager, _) = CreateManager();
        var first = manager.ImportPackage(Package(
            "first",
            """{"id":"first","name":"First","files":[{"source":"a.txt","destination":"a/a.txt"}]}""",
            ("a.txt", "A"))).Record;
        var second = manager.ImportPackage(Package(
            "second",
            """{"id":"second","name":"Second","files":[{"source":"b.txt","destination":"b/b.txt"}]}""",
            ("b.txt", "B"))).Record;

        string target = Target();
        manager.Install(first, target);
        Assert.True(first.Installed);

        manager.Toggle(first, false);
        var profile = manager.SaveProfile("Second only");

        ProfileSwitchResult result = manager.SwitchProfile(profile, target);

        Assert.False(manager.Get(first.Id)!.Installed);
        Assert.True(manager.Get(second.Id)!.Installed);
        Assert.False(File.Exists(Path.Combine(target, "a", "a.txt")));
        Assert.Equal("B", File.ReadAllText(Path.Combine(target, "b", "b.txt")));
        Assert.Contains("Second", result.Deployed);
        Assert.Contains("First", result.Unloaded);
        Assert.Empty(result.Failed);

        // A second switch is a no-op for packages that already match.
        ProfileSwitchResult again = manager.SwitchProfile(profile, target);
        Assert.Empty(again.Deployed);
        Assert.Empty(again.Unloaded);
        Assert.Contains("Second", again.Unchanged);
    }

    [Fact]
    public void PlanReportsReplacedExistingAndScriptFiles()
    {
        var (manager, _) = CreateManager();
        var mod = manager.ImportPackage(Package(
            "impact",
            """{"id":"impact","name":"Impact","files":[{"source":"config.ini","destination":"config.ini"},{"source":"boost.lua","destination":"scripts/boost.lua"}]}""",
            ("config.ini", "new"),
            ("boost.lua", "script"))).Record;

        string target = Target();
        File.WriteAllText(Path.Combine(target, "config.ini"), "original");

        DeploymentPlan plan = manager.BuildPlan(mod, target);

        Assert.True(plan.CanDeploy);
        Assert.Equal(1, plan.ReplacesExistingCount);
        Assert.Equal(1, plan.ScriptFileCount);
        Assert.Equal("original", File.ReadAllText(Path.Combine(target, "config.ini")));
    }

    private (ModManager Manager, string Data) CreateManager()
    {
        string data = Path.Combine(_root, "data-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(data);
        var profiles = new JsonStore<ProfileDatabase>(Path.Combine(data, "profiles.json"));
        var manager = new ModManager(
            new JsonStore<ModDatabase>(Path.Combine(data, "mods.json")),
            new JsonStore<HistoryDatabase>(Path.Combine(data, "history.json")),
            Path.Combine(_root, "mods-" + Guid.NewGuid().ToString("N")),
            Path.Combine(_root, "backups-" + Guid.NewGuid().ToString("N")),
            profiles);
        return (manager, data);
    }

    private string Target()
    {
        string target = Path.Combine(_root, "target-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(target);
        return target;
    }

    [Fact]
    public void PlanProfileSwitchReportsTheDiffAndUndoRestoresDeploymentState()
    {
        var (manager, _) = CreateManager();
        var first = manager.ImportPackage(Package(
            "first",
            """{"id":"first","name":"First","files":[{"source":"a.txt","destination":"a/a.txt"}]}""",
            ("a.txt", "A"))).Record;
        var second = manager.ImportPackage(Package(
            "second",
            """{"id":"second","name":"Second","files":[{"source":"b.txt","destination":"b/b.txt"}]}""",
            ("b.txt", "B"))).Record;

        string target = Target();
        manager.Install(first, target);
        manager.Toggle(first, false);
        var profile = manager.SaveProfile("Second only");

        ProfileSwitchPlan plan = manager.PlanProfileSwitch(profile, target);
        Assert.Contains(plan.ToUnload, mod => mod.Id == first.Id);
        Assert.Contains(plan.ToDeploy, mod => mod.Id == second.Id);

        manager.SwitchProfile(profile, target);
        Assert.False(manager.Get(first.Id)!.Installed);
        Assert.True(manager.Get(second.Id)!.Installed);

        UndoOutcome outcome = manager.UndoLast();
        Assert.True(outcome.Success, outcome.Message);
        Assert.True(manager.Get(first.Id)!.Installed);
        Assert.False(manager.Get(second.Id)!.Installed);
    }

    private string Package(string stem, string manifest, params (string Name, string Body)[] files)
    {
        string path = Path.Combine(_root, stem + "-" + Guid.NewGuid().ToString("N") + ".zip");
        using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
        using (var writer = new StreamWriter(archive.CreateEntry(Packages.ManifestFileName).Open(), new UTF8Encoding(false)))
        {
            writer.Write(manifest);
        }

        foreach (var (name, body) in files)
        {
            using var writer = new StreamWriter(archive.CreateEntry(name).Open(), new UTF8Encoding(false));
            writer.Write(body);
        }

        return path;
    }
}
