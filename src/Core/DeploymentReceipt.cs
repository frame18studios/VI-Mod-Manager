using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using ViModManager.Models;

namespace ViModManager.Core;

/// <summary>
/// A local, human-readable record of what is deployed. It contains paths and hashes only, never
/// file contents, and is meant for support posts. Nothing is uploaded.
/// </summary>
public static class DeploymentReceipt
{
    private const int MaxFilesPerPackage = 200;

    public static string BuildMarkdown(
        ModManager manager,
        string target,
        string appVersion,
        string channel)
    {
        List<ModRecord> mods = manager.ListMods()
            .Where(mod => mod.Installed)
            .OrderBy(mod => mod.Priority)
            .ThenBy(mod => mod.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var text = new StringBuilder();
        text.AppendLine("# VI Mod Manager deployment receipt");
        text.AppendLine();
        text.AppendLine("- App: " + appVersion + " (" + channel + ")");
        text.AppendLine("- Generated: " + DateTimeOffset.UtcNow.ToString("yyyy-MM-dd HH:mm:ss") + " UTC");
        text.AppendLine("- Target: `" + Clean(target) + "`");
        text.AppendLine("- Packages: " + mods.Count);

        if (mods.Count == 0)
        {
            text.AppendLine();
            text.AppendLine("Nothing is currently deployed.");
            return text.ToString();
        }

        foreach (ModRecord mod in mods)
        {
            text.AppendLine();
            text.AppendLine($"## {Clean(mod.Name)} {Clean(mod.Version)}".TrimEnd());
            text.AppendLine();
            text.AppendLine("- Package SHA-256: `" + Clean(mod.Sha256) + "`");
            text.AppendLine("- Files: " + mod.InstalledFiles.Count);

            foreach (string destination in mod.InstalledFiles
                         .Select(file => file.Destination)
                         .Take(MaxFilesPerPackage))
            {
                text.AppendLine("  - `" + Clean(destination) + "`");
            }

            if (mod.InstalledFiles.Count > MaxFilesPerPackage)
            {
                text.AppendLine($"  - ... and {mod.InstalledFiles.Count - MaxFilesPerPackage} more");
            }
        }

        return text.ToString();
    }

    private static string Clean(string value) => (value ?? "").Replace("`", "'", StringComparison.Ordinal);
}
