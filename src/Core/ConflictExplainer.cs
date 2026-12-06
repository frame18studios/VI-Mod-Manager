using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using ViModManager.Models;

namespace ViModManager.Core;

/// <summary>
/// Explains a destination conflict using only metadata already in the library: who claims the
/// path, which declared keys each package writes, and where two packages disagree on a key.
/// </summary>
public sealed record ConflictExplanation(
    string Destination,
    string Winner,
    IReadOnlyList<string> Claimants,
    IReadOnlyList<string> KeyConflicts);

public static class ConflictExplainer
{
    /// <summary>Explains a patch-only clash without implying a deploy override exists.</summary>
    public static ConflictExplanation ExplainPatch(PatchConflictNode node, ModManager manager) =>
        Explain(new ConflictNode(node.Destination, node.Claimants, "", node.WinnerName, false), manager);

    public static ConflictExplanation Explain(ConflictNode node, ModManager manager)
    {
        var claimants = new List<string>();
        var values = new Dictionary<string, List<(string Mod, string Value)>>(StringComparer.OrdinalIgnoreCase);

        foreach (var (id, name) in node.Claimants)
        {
            ModRecord? mod = manager.Get(id);
            if (mod is null)
            {
                claimants.Add(name + ": record not found");
                continue;
            }

            string summary = name + ": ";
            IReadOnlyList<TextPatch> patches;
            try
            {
                patches = TextPatches.Parse(manager.ManifestFor(mod));
            }
            catch (PackageException exception)
            {
                claimants.Add(name + ": manifest unreadable (" + exception.Message + ")");
                continue;
            }

            TextPatch? patch = patches.FirstOrDefault(candidate =>
                string.Equals(candidate.File, node.Destination, StringComparison.OrdinalIgnoreCase));
            if (patch is null)
            {
                summary += "replaces the whole file";
            }
            else
            {
                summary += patch.Set.Count == 1
                    ? "sets 1 key"
                    : $"sets {patch.Set.Count} keys";
                foreach (var pair in patch.Set)
                {
                    string value = Display(pair.Value);
                    if (!values.TryGetValue(pair.Key, out var list))
                    {
                        list = new List<(string, string)>();
                        values[pair.Key] = list;
                    }

                    list.Add((name, value));
                }
            }

            claimants.Add(summary);
        }

        var conflicts = new List<string>();
        foreach (var pair in values.OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase))
        {
            var distinct = pair.Value
                .Select(item => item.Value)
                .Distinct(StringComparer.Ordinal)
                .ToList();
            if (distinct.Count > 1)
            {
                conflicts.Add(
                    pair.Key + ": " + string.Join(" | ", pair.Value.Select(item => item.Mod + "=" + item.Value)));
            }
        }

        return new ConflictExplanation(node.Destination, node.WinnerName, claimants, conflicts);
    }

    private static string Display(JsonNode? value)
    {
        if (value is JsonValue scalar && scalar.TryGetValue<string>(out string? text))
        {
            return text;
        }

        return value?.ToJsonString() ?? "null";
    }
}
