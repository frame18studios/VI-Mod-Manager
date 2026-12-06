using System;
using System.Collections.Generic;
using System.Linq;
using ViModManager.Models;

namespace ViModManager.Core;

/// <summary>A game executable identity the user has labelled (for example "build 1.0").</summary>
public sealed class GameBuildRecord
{
    public string HashPrefix { get; set; } = "";
    public string Executable { get; set; } = "";
    public long Length { get; set; }
    public long LastWriteTicks { get; set; }
    public string Label { get; set; } = "";
    public string FirstSeen { get; set; } = "";
    public string LastSeen { get; set; } = "";
}

public sealed class GameBuildDatabase
{
    public List<GameBuildRecord> Builds { get; set; } = new();
}

/// <summary>One mod's declared game version compared with the labelled build.</summary>
public sealed record ModGameCompatibility(string ModName, string Declared, string State);

/// <summary>
/// A local compatibility matrix. The game fingerprint is an identity, not an official version;
/// the user labels each build once. A mod's declared <c>game_version</c> is then compared as text:
/// exact prefixes match, ranges are reported as unverified rather than guessed.
/// </summary>
public sealed class GameBuildStore
{
    private readonly JsonStore<GameBuildDatabase> _store;

    public GameBuildStore(JsonStore<GameBuildDatabase> store) => _store = store;

    public static GameBuildStore ForDataDirectory(string dataDirectory) =>
        new(new JsonStore<GameBuildDatabase>(System.IO.Path.Combine(dataDirectory, "game-builds.json")));

    public GameBuildRecord? Match(GameFingerprint? fingerprint)
    {
        if (fingerprint is null)
        {
            return null;
        }

        return _store.Current.Builds.FirstOrDefault(build =>
            string.Equals(build.HashPrefix, fingerprint.HashPrefix, StringComparison.OrdinalIgnoreCase)
            && build.Length == fingerprint.Length);
    }

    public GameBuildRecord Record(GameFingerprint fingerprint, string label)
    {
        string clean = label.Trim();
        if (clean.Length == 0)
        {
            throw new ArgumentException("A build label cannot be empty.", nameof(label));
        }

        GameBuildRecord? record = Match(fingerprint);
        string now = DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture);
        _store.Update(database =>
        {
            GameBuildRecord? current = database.Builds.FirstOrDefault(build =>
                string.Equals(build.HashPrefix, fingerprint.HashPrefix, StringComparison.OrdinalIgnoreCase)
                && build.Length == fingerprint.Length);
            if (current is null)
            {
                current = new GameBuildRecord
                {
                    HashPrefix = fingerprint.HashPrefix,
                    Executable = fingerprint.Executable,
                    Length = fingerprint.Length,
                    LastWriteTicks = fingerprint.LastWriteTicks,
                    Label = clean,
                    FirstSeen = now,
                    LastSeen = now,
                };
                database.Builds.Insert(0, current);
            }
            else
            {
                current.Label = clean;
                current.Executable = fingerprint.Executable;
                current.LastWriteTicks = fingerprint.LastWriteTicks;
                current.LastSeen = now;
            }
        });
        return record ?? Match(fingerprint)!;
    }

    /// <summary>
    /// Compares each mod's declared game version with the current build label. Empty declared
    /// values are ignored; ranges stay "unverified" because the app does not interpret them.
    /// </summary>
    public IReadOnlyList<ModGameCompatibility> Compatibility(
        IEnumerable<ModRecord> mods,
        string? currentLabel)
    {
        if (string.IsNullOrWhiteSpace(currentLabel))
        {
            return Array.Empty<ModGameCompatibility>();
        }

        string label = currentLabel.Trim();
        var result = new List<ModGameCompatibility>();
        foreach (ModRecord mod in mods)
        {
            foreach (PackageRequirement requirement in mod.Requirements.Where(r =>
                         string.Equals(r.Kind, "game", StringComparison.OrdinalIgnoreCase)))
            {
                string declared = requirement.Constraint.Trim();
                if (declared.Length == 0)
                {
                    continue;
                }

                bool range = declared.Any(character => character is '>' or '<' or '^' or '~' or '=');
                string state = range
                    ? "unverified"
                    : label.Equals(declared, StringComparison.OrdinalIgnoreCase)
                        || label.StartsWith(declared, StringComparison.OrdinalIgnoreCase)
                        || declared.StartsWith(label, StringComparison.OrdinalIgnoreCase)
                        ? "match"
                        : "mismatch";
                result.Add(new ModGameCompatibility(mod.Name, declared, state));
            }
        }

        return result;
    }
}
