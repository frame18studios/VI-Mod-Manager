using System;
using System.IO;
using ViModManager.Core;
using Xunit;

namespace ViModManager.Tests;

public sealed class AppUpdateTests : IDisposable
{
    private readonly string _root;

    public AppUpdateTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "vimm-update-" + Guid.NewGuid().ToString("N"));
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
    public void PlanAndSwapKeepTheOldBuildAsRollback()
    {
        string current = Path.Combine(_root, "ViModManager.exe");
        string next = Path.Combine(_root, "ViModManager-new.exe");
        File.WriteAllText(current, "old");
        File.WriteAllText(next, "new");

        AppUpdateSwapPlan plan = AppUpdate.Plan(current, next);

        Assert.True(plan.CanApply, plan.Detail);
        Assert.StartsWith("ViModManager.old-", Path.GetFileName(plan.BackupExe));
        AppUpdate.Swap(plan);
        Assert.Equal("new", File.ReadAllText(current));
        Assert.Equal("old", File.ReadAllText(plan.BackupExe));
    }

    [Fact]
    public void PlanRefusesTheSameFileAndMissingBuild()
    {
        string current = Path.Combine(_root, "ViModManager.exe");
        File.WriteAllText(current, "old");

        Assert.False(AppUpdate.Plan(current, current).CanApply);
        Assert.False(AppUpdate.Plan(current, Path.Combine(_root, "missing.exe")).CanApply);
    }

    [Fact]
    public void InspectRejectsNonExecutables()
    {
        string text = Path.Combine(_root, "notes.exe");
        File.WriteAllText(text, "not a pe");

        Assert.Throws<InvalidOperationException>(() => AppUpdate.Inspect(text));
        Assert.Throws<FileNotFoundException>(() =>
            AppUpdate.Inspect(Path.Combine(_root, "missing.exe")));
    }

    [Fact]
    public void HashForReadsChecksumFiles()
    {
        const string text = "abc123  ViModManager.exe\nDEF456 *ViModManager-light.exe\n";

        Assert.Equal("abc123", AppUpdate.HashFor(text, "ViModManager.exe"));
        Assert.Equal("DEF456", AppUpdate.HashFor(text, "ViModManager-light.exe"));
        Assert.Null(AppUpdate.HashFor(text, "other.exe"));
    }
}
