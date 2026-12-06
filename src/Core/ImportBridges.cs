using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using ViModManager.Models;

namespace ViModManager.Core;

/// <summary>
/// Reads another manager's load-order metadata and emits a normal `.vmmpack`. No other tool is
/// installed, started or modified; only plain text lists are read.
/// </summary>
public static class ImportBridges
{
    /// <summary>
    /// Reads a Mod Organizer 2 <c>modlist.txt</c> (or its profile folder). Lines beginning with
    /// <c>+</c> are enabled and <c>-</c> disabled; separators and unknown lines are skipped.
    /// </summary>
    public static ModpackDocument ReadMo2Profile(string path, string? name = null)
    {
        string full = Path.GetFullPath(path);
        string file = Directory.Exists(full) ? Path.Combine(full, "modlist.txt") : full;
        if (!File.Exists(file))
        {
            throw new PackageException("No modlist.txt was found at that path.");
        }

        var document = new ModpackDocument
        {
            Version = ModpackBundles.CurrentVersion,
            Name = string.IsNullOrWhiteSpace(name) ? "MO2 import" : name.Trim(),
            ProfileName = Directory.Exists(full) ? Path.GetFileName(full.TrimEnd(Path.DirectorySeparatorChar)) : "",
            CreatedAt = DateTimeOffset.UtcNow.ToString("O"),
        };

        int priority = 0;
        foreach (string raw in File.ReadLines(file))
        {
            string line = raw.Trim();
            if (line.Length < 2 || (line[0] != '+' && line[0] != '-'))
            {
                continue;
            }

            string modName = line[1..].Trim();
            if (modName.Length == 0 || modName.EndsWith("_separator", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            document.Entries.Add(new ModpackEntry
            {
                Name = modName,
                Version = "",
                Priority = priority++,
                Enabled = line[0] == '+',
                Kind = "Other",
            });
        }

        if (document.Entries.Count == 0)
        {
            document.Warnings.Add("The MO2 list contained no mod entries.");
        }

        document.Warnings.Add("Only names and enabled states were imported; packages, hashes and links must come from your library.");
        return document;
    }
}
