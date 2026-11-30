using System;
using System.Collections.Generic;
using System.Linq;

namespace ViModManager.Core;

/// <summary>A missing modpack entry that has a saved HTTPS link and can enter the download queue.</summary>
public sealed record ModpackQueueItem(
    string Label,
    string Url,
    string Sha256,
    long? Length);

/// <summary>
/// Missing packages split into link-bearing work and entries that need a manual import. Planning
/// makes no network call: items enter the queue only after the caller confirms this plan.
/// </summary>
public sealed record ModpackQueuePlan(
    IReadOnlyList<ModpackQueueItem> Items,
    IReadOnlyList<string> WithoutLinks,
    IReadOnlyList<string> Warnings)
{
    /// <summary>
    /// Returns the queue only after explicit confirmation. A cancelled confirmation never starts
    /// a download or leaves partial state behind.
    /// </summary>
    public IReadOnlyList<ModpackQueueItem> AfterConfirmation(bool confirmed) =>
        confirmed ? Items : Array.Empty<ModpackQueueItem>();
}

/// <summary>Turns the missing half of a modpack apply result into a bounded, deduplicated link queue.</summary>
public static class ModpackQueue
{
    private const int Sha256Length = 64;

    public static ModpackQueuePlan Plan(IEnumerable<ModpackEntry> missing)
    {
        ArgumentNullException.ThrowIfNull(missing);

        var items = new List<ModpackQueueItem>();
        var withoutLinks = new List<string>();
        var warnings = new List<string>();
        var seen = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        foreach (ModpackEntry entry in missing)
        {
            string label = Label(entry);
            Uri? uri = null;
            try
            {
                uri = PackageFetcher.ValidateUrl(entry.SourceUrl);
            }
            catch (PackageException)
            {
                // A missing or non-HTTPS link is not an error in the modpack itself; it only means
                // this entry cannot be queued automatically.
            }

            if (uri is null)
            {
                withoutLinks.Add(label);
                continue;
            }

            string hash = IsSha256(entry.Sha256) ? entry.Sha256 : "";
            if (hash.Length == 0 && entry.Sha256.Length > 0)
            {
                warnings.Add($"{label}: the saved hash is malformed, so this download will not be hash-checked.");
            }

            string url = uri.ToString();
            if (seen.TryGetValue(url, out int index))
            {
                ModpackQueueItem existing = items[index];
                if (existing.Sha256.Length == 0 && hash.Length > 0)
                {
                    items[index] = existing with { Sha256 = hash };
                }
                else if (existing.Sha256.Length > 0 && hash.Length > 0
                    && !string.Equals(existing.Sha256, hash, StringComparison.OrdinalIgnoreCase))
                {
                    warnings.Add($"{label}: two entries share one link but save different hashes; the first hash will be checked.");
                }

                continue;
            }

            seen[url] = items.Count;
            items.Add(new ModpackQueueItem(label, url, hash, entry.SourceLength));
        }

        return new ModpackQueuePlan(items, withoutLinks, warnings);
    }

    private static string Label(ModpackEntry entry)
    {
        string name = entry.Name.Length > 0 ? entry.Name : "Unnamed package";
        return entry.Version.Length > 0 ? $"{name} {entry.Version}" : name;
    }

    private static bool IsSha256(string value) =>
        value.Length == Sha256Length && value.All(Uri.IsHexDigit);
}
