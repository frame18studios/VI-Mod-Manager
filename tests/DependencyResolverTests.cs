using System.Collections.Generic;
using System.Linq;
using ViModManager.Core;
using ViModManager.Models;
using Xunit;

namespace ViModManager.Tests;

public sealed class DependencyResolverTests
{
    private static ModRecord Mod(string name, bool enabled = true, params string[] requires)
    {
        var mod = new ModRecord { Id = name.ToLowerInvariant(), Name = name, Enabled = enabled };
        foreach (string requirement in requires)
        {
            mod.Requirements.Add(new PackageRequirement { Name = requirement, Kind = "mod" });
        }

        return mod;
    }

    [Fact]
    public void OrdersDependenciesBeforeDependents()
    {
        var a = Mod("A", true, "B");
        var b = Mod("B", true, "C");
        var c = Mod("C");
        var plan = DependencyResolver.Resolve(new[] { a }, new[] { a, b, c });

        Assert.Equal(new[] { "C", "B", "A" }, plan.Ordered.Select(m => m.Name));
        Assert.Empty(plan.Missing);
        Assert.Empty(plan.Disabled);
        Assert.Empty(plan.Cycles);
    }

    [Fact]
    public void ReportsMissingAndDisabledRequirements()
    {
        var a = Mod("A", true, "B", "Z");
        var b = Mod("B", enabled: false);
        var plan = DependencyResolver.Resolve(new[] { a }, new[] { a, b });

        Assert.Equal(new[] { "A" }, plan.Ordered.Select(m => m.Name));
        Assert.Contains("Z", plan.Missing);
        Assert.Contains("B", plan.Disabled);
    }

    [Fact]
    public void ReportsACycleWithoutLooping()
    {
        var a = Mod("A", true, "B");
        var b = Mod("B", true, "A");
        var plan = DependencyResolver.Resolve(new[] { a }, new[] { a, b });

        Assert.NotEmpty(plan.Cycles);
        Assert.Equal(2, plan.Ordered.Count);
    }

    [Fact]
    public void OptionalRequirementsAreIgnored()
    {
        var a = Mod("A");
        a.Requirements.Add(new PackageRequirement { Name = "Z", Optional = true });
        var plan = DependencyResolver.Resolve(new[] { a }, new[] { a });

        Assert.Empty(plan.Missing);
        Assert.Single(plan.Ordered);
    }
}
