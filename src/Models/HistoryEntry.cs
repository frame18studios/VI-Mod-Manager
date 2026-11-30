using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace ViModManager.Models;

public sealed class HistoryEntry
{
    /// <summary>Stable id so the history page can hand one entry back to the manager.</summary>
    public string Id { get; set; } = "";

    public string Time { get; set; } = "";
    public string Action { get; set; } = "";
    public string Mod { get; set; } = "";
    public string Detail { get; set; } = "";

    /// <summary>Package the entry belongs to, empty for entries without a deployment snapshot.</summary>
    public string ModId { get; set; } = "";

    /// <summary>Whether the package was deployed immediately before the recorded action.</summary>
    public bool PreviousInstalled { get; set; }

    public string? PreviousPackage { get; set; }
    public string? PreviousHash { get; set; }

    /// <summary>Earlier archive kept under the data root so a replaced package can be restored.</summary>
    public string? PreviousArchive { get; set; }

    [JsonIgnore]
    public bool CanRestore =>
        ModId.Length > 0 && (!PreviousInstalled || PreviousPackage is not null);
}

public sealed class HistoryDatabase
{
    public List<HistoryEntry> Entries { get; set; } = new();
}
