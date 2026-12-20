using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Serialization;
using ViModManager.Core;

namespace ViModManager.Models;

/// <summary>Broad category used for filtering and badges. Mod contents are still deployed as opaque bytes.</summary>
public sealed class ModRecord
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Version { get; set; } = "Unknown";
    public string Author { get; set; } = "Unknown";
    public string Description { get; set; } = "No description provided.";
    public string Package { get; set; } = "";
    public bool Enabled { get; set; } = true;
    public bool Installed { get; set; }
    public bool HasManifest { get; set; }
    public int FileCount { get; set; }
    public string Sha256 { get; set; } = "";
    public int Priority { get; set; }
    public string Kind { get; set; } = "Other";

    /// <summary>HTTPS link this package was fetched from, if any. Never a local file path.</summary>
    public string SourceUrl { get; set; } = "";
    public string SourceETag { get; set; } = "";
    public string SourceLastModified { get; set; } = "";
    public long? SourceLength { get; set; }

    /// <summary>
    /// When true a manifest-less package deploys every safe ZIP entry as a loose file.
    /// Turn this off to keep such a package catalogued but inert.
    /// </summary>
    public bool AutoDeploy { get; set; }

    /// <summary>Auto-detected source/destination pairs for manifest-less packages.</summary>
    public List<AutoFile> AutoFiles { get; set; } = new();

    /// <summary>Inert dependency/version declarations read from the manifest, never executed.</summary>
    public List<PackageRequirement> Requirements { get; set; } = new();

    /// <summary>
    /// Optional file group ids chosen from a manifest's <c>file_groups</c>. The separate flag keeps
    /// an explicit "no groups" choice distinct from "use the manifest defaults".
    /// </summary>
    public List<string> SelectedFileGroups { get; set; } = new();
    public bool UseDefaultFileGroups { get; set; } = true;

    public Dictionary<string, string> Config { get; set; } = new();
    public List<InstalledFile> InstalledFiles { get; set; } = new();
    public string? InstallId { get; set; }
    public string? LoadedAt { get; set; }

    /// <summary>Preserves unknown nested fields written by a newer schema-1 build.</summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtensionData { get; set; }

    /// <summary>Readable name used by list automation and debugging.</summary>
    public override string ToString() => Name.Length == 0 ? "Mod" : Name;
}

public sealed class AutoFile
{
    public string Source { get; set; } = "";
    public string Destination { get; set; } = "";
}

/// <summary>A per-destination winner chosen in the conflict tree instead of by load order.</summary>
public sealed class FileOverride
{
    public string Destination { get; set; } = "";
    public string WinnerId { get; set; } = "";
}

public sealed class InstalledFile
{
    public string Destination { get; set; } = "";

    /// <summary>The original file as it existed before the first deployment, if any.</summary>
    public string? Backup { get; set; }
    public string? BackupHash { get; set; }

    /// <summary>
    /// A snapshot of the currently generated file taken for one config-update transaction. It is
    /// separate from <see cref="Backup"/> so a failed update restores the last working config
    /// instead of deleting it when no original file existed.
    /// </summary>
    public string? TransactionBackup { get; set; }
    public string? TransactionBackupHash { get; set; }

    public string InstalledHash { get; set; } = "";

    /// <summary>
    /// Uncompressed size and CRC-32 of the archive entry that produced this file. A replacement
    /// whose entry matches both can keep the deployed bytes instead of extracting them again.
    /// </summary>
    public long SourceSize { get; set; }
    public uint SourceCrc { get; set; }

    public string Kind { get; set; } = "file";

    /// <summary>Preserves unknown nested fields written by a newer schema-1 build.</summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtensionData { get; set; }
}

public sealed class ModDatabase
{
    public List<ModRecord> Mods { get; set; } = new();
    public List<FileOverride> FileOverrides { get; set; } = new();
}
