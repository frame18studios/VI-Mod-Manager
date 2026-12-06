using System;
using System.Collections.Generic;
using System.Linq;
using ViModManager.Models;

namespace ViModManager.Core;

/// <summary>
/// Resolved dependency closure for one or more packages. Missing/disabled requirements are
/// reported, never downloaded or enabled automatically.
/// </summary>
public sealed record DependencyPlan(
    IReadOnlyList<ModRecord> Ordered,
    IReadOnlyList<ModRecord> ToDeploy,
    IReadOnlyList<string> Missing,
    IReadOnlyList<string> Disabled,
    IReadOnlyList<string> Cycles);

/// <summary>
/// Orders packages so a dependency comes before the package that declares it. Requirements are
/// inert metadata: this never installs, downloads, enables or executes anything.
/// </summary>
public static class DependencyResolver
{
    public static DependencyPlan Resolve(IEnumerable<ModRecord> requested, IEnumerable<ModRecord> library)
    {
        var all = library
            .Concat(requested)
            .GroupBy(mod => mod.Id, StringComparer.Ordinal)
            .Select(group => group.First())
            .ToList();
        var requestedList = requested
            .GroupBy(mod => mod.Id, StringComparer.Ordinal)
            .Select(group => group.First())
            .ToList();

        // Prefer an enabled package when two entries share a display name.
        var byName = new Dictionary<string, ModRecord>(StringComparer.OrdinalIgnoreCase);
        foreach (ModRecord mod in all
                     .OrderByDescending(mod => mod.Enabled)
                     .ThenByDescending(mod => mod.Priority))
        {
            byName.TryAdd(mod.Name, mod);
        }

        var closure = new HashSet<string>(requestedList.Select(mod => mod.Id), StringComparer.Ordinal);
        var queue = new Queue<ModRecord>(requestedList);
        var missing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var disabled = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        while (queue.Count > 0)
        {
            ModRecord mod = queue.Dequeue();
            foreach (PackageRequirement requirement in mod.Requirements.Where(r => !r.Optional))
            {
                if (string.IsNullOrWhiteSpace(requirement.Name)
                    || string.Equals(requirement.Name, mod.Name, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (!byName.TryGetValue(requirement.Name, out ModRecord? dependency))
                {
                    missing.Add(requirement.Name);
                    continue;
                }

                if (!dependency.Enabled)
                {
                    disabled.Add(dependency.Name);
                    continue;
                }

                if (closure.Add(dependency.Id))
                {
                    queue.Enqueue(dependency);
                }
            }
        }

        var nodes = all.Where(mod => closure.Contains(mod.Id)).ToList();
        var state = new Dictionary<string, int>(StringComparer.Ordinal); // 0 unseen, 1 visiting, 2 done
        var ordered = new List<ModRecord>();
        var cycles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void Visit(ModRecord mod)
        {
            state.TryGetValue(mod.Id, out int current);
            if (current == 2)
            {
                return;
            }

            if (current == 1)
            {
                cycles.Add(mod.Name);
                return;
            }

            state[mod.Id] = 1;
            foreach (PackageRequirement requirement in mod.Requirements.Where(r => !r.Optional))
            {
                if (!byName.TryGetValue(requirement.Name, out ModRecord? dependency)
                    || !closure.Contains(dependency.Id)
                    || dependency.Id == mod.Id)
                {
                    continue;
                }

                state.TryGetValue(dependency.Id, out int dependencyState);
                if (dependencyState == 1)
                {
                    cycles.Add($"{mod.Name} <-> {dependency.Name}");
                }
                else
                {
                    Visit(dependency);
                }
            }

            state[mod.Id] = 2;
            ordered.Add(mod);
        }

        foreach (ModRecord node in nodes.OrderBy(mod => mod.Priority))
        {
            Visit(node);
        }

        return new DependencyPlan(
            ordered,
            ordered.Where(mod => !mod.Installed).ToList(),
            missing.OrderBy(name => name, StringComparer.OrdinalIgnoreCase).ToList(),
            disabled.OrderBy(name => name, StringComparer.OrdinalIgnoreCase).ToList(),
            cycles.OrderBy(name => name, StringComparer.OrdinalIgnoreCase).ToList());
    }
}
