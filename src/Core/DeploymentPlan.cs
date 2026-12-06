using System;
using System.Collections.Generic;
using System.Linq;
using ViModManager.Models;

namespace ViModManager.Core;

/// <summary>What one source file will do to one destination in the target folder.</summary>
public sealed class DeploymentPlanEntry
{
    public string Source { get; set; } = "";
    public string Destination { get; set; } = "";

    /// <summary>"add", "replace" or "keep".</summary>
    public string Action { get; set; } = "add";

    /// <summary>Uncompressed bytes that will be written to the destination.</summary>
    public long BytesToWrite { get; set; }

    /// <summary>Bytes of an existing destination that must be copied into a backup first.</summary>
    public long BytesToBackup { get; set; }

    /// <summary>Name of an installed package that also claims this destination, if any.</summary>
    public string? ConflictOwner { get; set; }

    /// <summary>True when this entry is a manifest-declared text patch, not an archive payload.</summary>
    public bool IsPatch { get; set; }

    /// <summary>
    /// The deployed record whose bytes this plan keeps. Set only when an incremental replacement
    /// verified the destination unchanged, so the install writes nothing for this entry.
    /// </summary>
    public InstalledFile? ReusePrevious { get; set; }
}

/// <summary>
/// A read-only description of a deployment computed before a single destination byte is touched.
/// The same plan drives install preflight and the UI dialog so they cannot disagree.
/// </summary>
public sealed class DeploymentPlan
{
    public List<DeploymentPlanEntry> Entries { get; } = new();
    public List<string> Blockers { get; } = new();
    public List<string> Warnings { get; } = new();

    /// <summary>Set when the package archive no longer matches its import-time hash.</summary>
    public string? IntegrityError { get; set; }

    /// <summary>Available bytes on the target volume after the planned writes and headroom.</summary>
    public long FreeSpaceAfter { get; set; }

    public long BytesToWrite => Entries.Sum(entry => entry.BytesToWrite);
    public long BytesToBackup => Entries.Sum(entry => entry.BytesToBackup);
    public int AddCount => Entries.Count(entry => entry.Action == "add");
    public int ReplaceCount => Entries.Count(entry => entry.Action == "replace");
    public int KeepCount => Entries.Count(entry => entry.Action == "keep");
    public bool CanDeploy => Blockers.Count == 0;

    private static readonly HashSet<string> ScriptExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".lua", ".asi", ".cs", ".vb", ".js", ".py", ".bat", ".cmd", ".ps1",
    };

    /// <summary>Files that will replace bytes already in the target folder.</summary>
    public int ReplacesExistingCount => Entries.Count(entry => entry.Action == "replace");

    /// <summary>Entries that add a script-like file; metadata only, nothing is ever executed.</summary>
    public int ScriptFileCount => Entries.Count(entry =>
    {
        string destination = entry.Destination;
        int dot = destination.LastIndexOf('.');
        return dot >= 0 && ScriptExtensions.Contains(destination[dot..]);
    });
}
