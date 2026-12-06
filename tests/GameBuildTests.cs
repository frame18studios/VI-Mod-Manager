using System;
using System.IO;
using System.Linq;
using ViModManager.Core;
using ViModManager.Models;
using Xunit;

namespace ViModManager.Tests;

public sealed class GameBuildTests : IDisposable
{
    private readonly string _root;

    public GameBuildTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "vimm-builds-" + Guid.NewGuid().ToString("N"));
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
            // best-effort
        }
    }

    private GameBuildStore Store() =>
        GameBuildStore.ForDataDirectory(_root);

    [Fact]
    public void LabelsAreMatchedByFingerprint()
    {
        var store = Store();
        var fingerprint = new GameFingerprint("game.exe", 1234, 42, "abcd1234");

        Assert.Null(store.Match(fingerprint));
        store.Record(fingerprint, "1.0");
        GameBuildRecord? match = store.Match(fingerprint);

        Assert.NotNull(match);
        Assert.Equal("1.0", match!.Label);
        Assert.Null(store.Match(new GameFingerprint("game.exe", 9999, 42, "abcd1234")));
    }

    [Fact]
    public void CompatibilityMatchesPrefixesAndFlagsRanges()
    {
        var store = Store();
        var mod = new ModRecord { Id = "m", Name = "M" };
        mod.Requirements.Add(new PackageRequirement { Kind = "game", Constraint = "1.0" });
        var range = new ModRecord { Id = "r", Name = "R" };
        range.Requirements.Add(new PackageRequirement { Kind = "game", Constraint = ">=1.0" });

        var mods = new[] { mod, range };
        Assert.Equal("match", store.Compatibility(mods, "1.0.2").Single(item => item.ModName == "M").State);
        Assert.Equal("mismatch", store.Compatibility(mods, "0.9").Single(item => item.ModName == "M").State);
        Assert.Equal("unverified", store.Compatibility(mods, "1.0").Single(item => item.ModName == "R").State);
        Assert.Empty(store.Compatibility(mods, ""));
    }
}
