using System;
using System.Collections.Generic;
using System.Linq;
using ViModManager.Models;

namespace ViModManager.Core;

/// <summary>
/// Explains an overlap using the same order the deployment path uses: higher Priority wins, and a
/// tie is resolved by the later name. Mod IDs are the primary lookup key so two packages sharing a
/// display name, or a package renamed after the conflict was recorded, still resolve correctly.
/// </summary>
public static class ConflictResolver
{
    public static (ModRecord? First, ModRecord? Second) Resolve(
        Conflict conflict,
        IEnumerable<ModRecord> mods)
    {
        var list = mods as IReadOnlyList<ModRecord> ?? mods.ToList();
        ModRecord? first = Find(list, conflict.FirstId, conflict.First);
        ModRecord? second = Find(list, conflict.SecondId, conflict.Second);

        // Identical display names with no usable IDs can collapse both lookups onto one record.
        // Prefer a different record with the second name so the UI never reports "X → X".
        if (first is not null && ReferenceEquals(first, second))
        {
            second = list.FirstOrDefault(candidate =>
                !ReferenceEquals(candidate, first)
                && string.Equals(candidate.Name, conflict.Second, StringComparison.OrdinalIgnoreCase));
        }

        return (first, second);
    }

    /// <summary>Returns the assigned winner first, then falls back to load order.</summary>
    public static ModRecord? Winner(Conflict conflict, IReadOnlyList<ModRecord> mods)
    {
        var (first, second) = Resolve(conflict, mods);
        if (!string.IsNullOrWhiteSpace(conflict.WinnerId))
        {
            ModRecord? assigned = mods.FirstOrDefault(candidate =>
                string.Equals(candidate.Id, conflict.WinnerId, StringComparison.Ordinal));
            if (assigned is not null && (assigned == first || assigned == second))
            {
                return assigned;
            }
        }

        if (first is null)
        {
            return second;
        }

        if (second is null)
        {
            return first;
        }

        bool firstWins = first.Priority > second.Priority
            || (first.Priority == second.Priority
                && string.Compare(first.Name, second.Name, StringComparison.OrdinalIgnoreCase) >= 0);
        return firstWins ? first : second;
    }

    public static string WinnerName(Conflict conflict, IReadOnlyList<ModRecord> mods) =>
        Winner(conflict, mods)?.Name ?? conflict.Second;

    public static string LoserName(Conflict conflict, IReadOnlyList<ModRecord> mods)
    {
        var (first, second) = Resolve(conflict, mods);
        string firstName = first?.Name ?? conflict.First;
        string secondName = second?.Name ?? conflict.Second;
        return string.Equals(WinnerName(conflict, mods), secondName, StringComparison.OrdinalIgnoreCase)
            ? firstName
            : secondName;
    }

    private static ModRecord? Find(IReadOnlyList<ModRecord> mods, string id, string name)
    {
        if (!string.IsNullOrWhiteSpace(id))
        {
            ModRecord? byId = mods.FirstOrDefault(candidate =>
                string.Equals(candidate.Id, id, StringComparison.OrdinalIgnoreCase));
            if (byId is not null)
            {
                return byId;
            }
        }

        return mods.FirstOrDefault(candidate =>
            string.Equals(candidate.Name, name, StringComparison.OrdinalIgnoreCase));
    }
}
