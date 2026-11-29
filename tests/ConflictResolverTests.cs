using System.Collections.Generic;
using ViModManager.Core;
using ViModManager.Models;
using Xunit;

namespace ViModManager.Tests;

public sealed class ConflictResolverTests
{
    [Fact]
    public void HigherPriorityWinsRegardlessOfConflictOrder()
    {
        var conflict = new Conflict("shared.bin", "Alpha", "Beta");
        var mods = new List<ModRecord>
        {
            new() { Name = "Alpha", Priority = 1 },
            new() { Name = "Beta", Priority = 9 },
        };

        Assert.Equal("Beta", ConflictResolver.WinnerName(conflict, mods));
        Assert.Equal("Alpha", ConflictResolver.LoserName(conflict, mods));
    }

    [Fact]
    public void PriorityTieGoesToTheLaterNameInLoadOrder()
    {
        var conflict = new Conflict("shared.bin", "Zebra", "Alpha");
        var mods = new List<ModRecord>
        {
            new() { Name = "Zebra", Priority = 3 },
            new() { Name = "Alpha", Priority = 3 },
        };

        Assert.Equal("Zebra", ConflictResolver.WinnerName(conflict, mods));
        Assert.Equal("Alpha", ConflictResolver.LoserName(conflict, mods));
    }

    [Fact]
    public void MissingRecordsFallBackToTheRecordedSecondName()
    {
        var conflict = new Conflict("shared.bin", "Gone A", "Gone B");

        Assert.Equal("Gone B", ConflictResolver.WinnerName(conflict, new List<ModRecord>()));
    }

    [Fact]
    public void DuplicateDisplayNamesAreDisambiguatedById()
    {
        var conflict = new Conflict(
            "shared.bin", "Same", "Same", "id-alpha", "id-beta");
        var mods = new List<ModRecord>
        {
            new() { Id = "id-alpha", Name = "Same", Priority = 1 },
            new() { Id = "id-beta", Name = "Same", Priority = 9 },
        };

        var (first, second) = ConflictResolver.Resolve(conflict, mods);
        Assert.Equal("id-alpha", first!.Id);
        Assert.Equal("id-beta", second!.Id);

        // Names are identical, but both sides must still resolve to distinct records so the
        // load-order tie/priority rule can pick the correct winner.
        Assert.NotSame(first, second);
        Assert.Equal(9, second!.Priority);
    }

    [Fact]
    public void RenamedPackageStillResolvesById()
    {
        var conflict = new Conflict(
            "shared.bin", "Old Name", "Other", "id-renamed", "id-other");
        var mods = new List<ModRecord>
        {
            new() { Id = "id-renamed", Name = "New Name", Priority = 8 },
            new() { Id = "id-other", Name = "Other", Priority = 2 },
        };

        Assert.Equal("New Name", ConflictResolver.WinnerName(conflict, mods));
        Assert.Equal("Other", ConflictResolver.LoserName(conflict, mods));
    }

    [Fact]
    public void DuplicateNamesWithoutIdsNeverCollapseToOneWinner()
    {
        var conflict = new Conflict("shared.bin", "Same", "Same");
        var mods = new List<ModRecord>
        {
            new() { Id = "a", Name = "Same", Priority = 1 },
            new() { Id = "b", Name = "Same", Priority = 2 },
        };

        var (first, second) = ConflictResolver.Resolve(conflict, mods);
        Assert.NotNull(first);
        Assert.NotNull(second);
        Assert.NotSame(first, second);
    }
}
