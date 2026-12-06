using System;
using System.IO;
using ViModManager.Core;
using Xunit;

namespace ViModManager.Tests;

public sealed class DataRootTests : IDisposable
{
    private readonly string _root;

    public DataRootTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "vimm-root-" + Guid.NewGuid().ToString("N"));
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

    private static bool OverriddenByEnvironment =>
        !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("VIMM_DATA_ROOT"))
        || !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("VMM_DATA_ROOT"));

    [Fact]
    public void DefaultRootIsTheVimmFolderBesideTheApp()
    {
        if (OverriddenByEnvironment)
        {
            return;
        }

        string resolved = AppServices.ResolveRoot(baseDirectory: _root);

        Assert.Equal(Path.Combine(Path.GetFullPath(_root), "VIMM"), resolved);
    }

    [Fact]
    public void ExistingRootBesideTheAppKeepsItsLayout()
    {
        if (OverriddenByEnvironment)
        {
            return;
        }

        Directory.CreateDirectory(Path.Combine(_root, "data"));
        File.WriteAllText(Path.Combine(_root, "data", "mods.json"), "{}");

        string resolved = AppServices.ResolveRoot(baseDirectory: _root);

        Assert.Equal(Path.GetFullPath(_root), resolved);
    }

    [Fact]
    public void VimmFolderWinsOnceItHasALibrary()
    {
        if (OverriddenByEnvironment)
        {
            return;
        }

        Directory.CreateDirectory(Path.Combine(_root, "data"));
        File.WriteAllText(Path.Combine(_root, "data", "mods.json"), "{}");
        string folder = Path.Combine(_root, "VIMM", "data");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "mods.json"), "{}");

        string resolved = AppServices.ResolveRoot(baseDirectory: _root);

        Assert.Equal(Path.Combine(Path.GetFullPath(_root), "VIMM"), resolved);
    }

    [Fact]
    public void ExplicitRootIsUsedAsGiven()
    {
        string explicitRoot = Path.Combine(_root, "custom");

        Assert.Equal(Path.GetFullPath(explicitRoot), AppServices.ResolveRoot(explicitRoot, _root));
    }
}
