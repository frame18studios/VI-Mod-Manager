using System;
using System.IO;
using System.Linq;
using ViModManager.Core;
using ViModManager.Models;
using Xunit;

namespace ViModManager.Tests;

public sealed class TreeBaselineTests : IDisposable
{
    private readonly string _root;

    public TreeBaselineTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "vimm-tree-" + Guid.NewGuid().ToString("N"));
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
            // best-effort cleanup
        }
    }

    [Fact]
    public void VerifyReportsAddedRemovedAndChangedFilesWithOwners()
    {
        string target = Path.Combine(_root, "target");
        Directory.CreateDirectory(Path.Combine(target, "data"));
        File.WriteAllText(Path.Combine(target, "data", "base.ini"), "base");
        File.WriteAllText(Path.Combine(target, "keep.txt"), "keep");

        string data = Path.Combine(_root, "data");
        Directory.CreateDirectory(data);
        var store = new TreeBaselineStore(new JsonStore<TreeBaselineDatabase>(
            Path.Combine(data, "tree-baseline.json")));

        store.Capture(target);
        File.WriteAllText(Path.Combine(target, "data", "base.ini"), "changed");
        File.Delete(Path.Combine(target, "keep.txt"));
        File.WriteAllText(Path.Combine(target, "mod.lua"), "script");

        var owners = new[] { ("mod.lua", "Test Mod") }
            .ToDictionary(pair => pair.Item1, pair => pair.Item2, StringComparer.OrdinalIgnoreCase);
        TreeBaselineDiff diff = store.Verify(target, owners);

        Assert.True(diff.HasBaseline);
        Assert.Contains(diff.Changes, change => change.Path == "data/base.ini" && change.State == "changed");
        Assert.Contains(diff.Changes, change => change.Path == "keep.txt" && change.State == "removed");
        Assert.Contains(diff.Changes, change =>
            change.Path == "mod.lua" && change.State == "added" && change.Owner == "Test Mod");
    }

    [Fact]
    public void MissingBaselineIsReportedInsteadOfGuessed()
    {
        var store = new TreeBaselineStore(new JsonStore<TreeBaselineDatabase>(
            Path.Combine(_root, "tree-baseline.json")));
        TreeBaselineDiff diff = store.Verify(_root);
        Assert.False(diff.HasBaseline);
        Assert.Empty(diff.Changes);
    }
}
