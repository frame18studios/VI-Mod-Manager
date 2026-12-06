using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ViModManager.Models;

// ---------------------------------------------------------------- baselines

/// <summary>
/// The original bytes a package replaced in a target folder. The baseline is advisory: it lets the
/// app warn about external drift before a destructive action, without ever rewriting such a file.
/// </summary>
public sealed class BaselineRecord
{
    public string Id { get; set; } = "";
    public string ModId { get; set; } = "";
    public string ModName { get; set; } = "";
    public string Package { get; set; } = "";
    public string PackageHash { get; set; } = "";
    public string TargetDir { get; set; } = "";
    public string CreatedAt { get; set; } = "";
    public List<BaselineFile> Files { get; set; } = new();
}

public sealed class BaselineFile
{
    public string Destination { get; set; } = "";
    public bool OriginalExisted { get; set; }
    public string? OriginalHash { get; set; }
    public string DeployedHash { get; set; } = "";
}

public sealed class BaselineDatabase
{
    public List<BaselineRecord> Baselines { get; set; } = new();
}

public sealed record BaselineDriftFile(
    string Destination,
    string State,
    string? ExpectedHash,
    string? ActualHash);

/// <summary>Files below a deployment baseline that no longer match what was deployed.</summary>
public sealed class BaselineDrift
{
    public List<BaselineDriftFile> Files { get; } = new();
    public bool IsDrifted => Files.Count > 0;
    public int Changed => Files.FindAll(file => file.State == "changed").Count;
    public int Missing => Files.FindAll(file => file.State == "missing").Count;
}

// -------------------------------------------------------------------- trash

public sealed class TrashEntry
{
    public string Id { get; set; } = "";
    public string Time { get; set; } = "";
    public string Kind { get; set; } = "";

    /// <summary>Short user-facing description of what was moved aside.</summary>
    public string Label { get; set; } = "";

    /// <summary>Where the data lived before it was moved (absolute, for display and restore).</summary>
    public string OriginalPath { get; set; } = "";

    /// <summary>Name inside the private trash folder. Never an absolute path.</summary>
    public string TrashName { get; set; } = "";

    public bool IsDirectory { get; set; }
    public long Bytes { get; set; }
    public string Detail { get; set; } = "";
}

public sealed class TrashDatabase
{
    public List<TrashEntry> Entries { get; set; } = new();
}

// ------------------------------------------------------------- tree baseline

/// <summary>One file recorded in a pristine target-folder snapshot.</summary>
public sealed class TreeBaselineFile
{
    public string Path { get; set; } = "";
    public long Size { get; set; }

    /// <summary>SHA-256 for files up to the hashing limit; null for larger files.</summary>
    public string? Hash { get; set; }
}

public sealed class TreeBaselineRecord
{
    public string TargetDir { get; set; } = "";
    public string CreatedAt { get; set; } = "";
    public List<TreeBaselineFile> Files { get; set; } = new();
}

public sealed class TreeBaselineDatabase
{
    public List<TreeBaselineRecord> Targets { get; set; } = new();
}

// --------------------------------------------------------------------- undo

public sealed class UndoRecord
{
    public string Id { get; set; } = "";
    public string Time { get; set; } = "";
    public string Kind { get; set; } = "";
    public string Label { get; set; } = "";
    public string Detail { get; set; } = "";

    public string ModId { get; set; } = "";
    public string TargetDir { get; set; } = "";
    public string ReplacementId { get; set; } = "";
    public bool WasInstalled { get; set; }

    /// <summary>Serialized <see cref="ModRecord"/> restored by a remove or replace undo.</summary>
    public string? RestoreModJson { get; set; }

    /// <summary>Serialized <see cref="HistoryDatabase"/> restored by a clear-log undo.</summary>
    public string? RestoreHistoryJson { get; set; }

    /// <summary>Serialized <see cref="FileOverride"/> entries removed with a package.</summary>
    public string? RestoreOverridesJson { get; set; }

    /// <summary>Old archive kept under the history folder, as a file name only.</summary>
    public string? RestoreArchive { get; set; }

    /// <summary>Original package file name inside the library, for restoring a removed package.</summary>
    public string? OriginalPackage { get; set; }

    public List<string> ModIds { get; set; } = new();

    /// <summary>Packages that were deployed before a profile switch and must be redeployed by undo.</summary>
    public List<string> RestoreInstalledIds { get; set; } = new();
    public List<string> TrashIds { get; set; } = new();
    public List<UndoFile> Files { get; set; } = new();
}

public sealed class UndoFile
{
    /// <summary>Absolute path the operation wrote or deleted.</summary>
    public string Destination { get; set; } = "";

    /// <summary>Absolute snapshot path under the undo folder, or a canonical source for compact.</summary>
    public string Snapshot { get; set; } = "";

    public string? Hash { get; set; }
    public bool Existed { get; set; } = true;

    /// <summary>For repair: the deployed hash to put back on the library record.</summary>
    public string? PriorInstalledHash { get; set; }
}

public sealed class UndoDatabase
{
    public UndoRecord? Last { get; set; }
}

/// <summary>Serialization settings shared by the safety records and their embedded JSON blobs.</summary>
public static class SafetyJson
{
    public static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = false,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };
}
