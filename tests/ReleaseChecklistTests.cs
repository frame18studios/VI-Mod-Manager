using System;
using System.IO;
using ViModManager.Core;
using Xunit;

namespace ViModManager.Tests;

/// <summary>Release-checklist enforcement.</summary>
public sealed class ReleaseChecklistTests : IDisposable
{
    private readonly string _root;

    public ReleaseChecklistTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "vimm-checklist-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(_root, "docs"));
        Directory.CreateDirectory(Path.Combine(_root, "tests"));
        File.WriteAllText(Path.Combine(_root, "README.md"), "# demo");
        File.WriteAllText(Path.Combine(_root, "LICENSE"), "MIT");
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

    private ReleaseChecklistInput Input(bool build = true, bool tests = true, bool requireSigned = false, string signing = "Unsigned")
        => new(
            _root,
            AppVersion: "1.0",
            BuildSucceeded: build,
            TestsPassed: tests,
            TestsTotal: 266,
            TestsFailed: tests ? 0 : 1,
            SigningStatus: signing,
            NoTelemetry: true,
            NoAutoUpdater: true,
            NoPackageExecution: true,
            NoPrivilegeEscalation: true,
            RequireSignedRelease: requireSigned);

    [Fact]
    public void BlockedWhenRequiredGateUnsatisfied()
    {
        ReleaseChecklistResult failBuild = ReleaseChecklist.Evaluate(Input(build: false));
        Assert.False(failBuild.AllSatisfied);
        Assert.True(failBuild.Blocked);
        Assert.Contains(failBuild.Failures, f => f.Contains("build", StringComparison.OrdinalIgnoreCase));

        ReleaseChecklistResult failTests = ReleaseChecklist.Evaluate(Input(tests: false));
        Assert.False(failTests.AllSatisfied);
    }

    [Fact]
    public void NoTierWordingInDocsIsEnforced()
    {
        File.WriteAllText(Path.Combine(_root, "docs", "x.md"), "Stage 1 tier 0");
        ReleaseChecklistResult result = ReleaseChecklist.Evaluate(Input());
        Assert.False(result.AllSatisfied);
    }

    [Fact]
    public void SignedReleaseRequiresRealSignedStatusNotUnsignedSubstring()
    {
        ReleaseChecklistResult unsigned = ReleaseChecklist.Evaluate(Input(requireSigned: true, signing: "Unsigned"));
        Assert.False(unsigned.AllSatisfied);

        ReleaseChecklistResult pending = ReleaseChecklist.Evaluate(Input(requireSigned: true, signing: "SignPath application pending — builds are unsigned"));
        Assert.False(pending.AllSatisfied);

        ReleaseChecklistResult signed = ReleaseChecklist.Evaluate(Input(requireSigned: true, signing: "Authenticode signed; verified"));
        Assert.DoesNotContain(signed.Failures, f => f.Contains("Signed release", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void RenderShowsCheckboxesAndVerdict()
    {
        string rendered = ReleaseChecklist.Render(ReleaseChecklist.Evaluate(Input()));
        Assert.Contains("[x]", rendered);
        Assert.Contains("# Release checklist", rendered);
    }
}
