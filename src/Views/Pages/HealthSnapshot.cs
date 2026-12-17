using System;
using System.Collections.Generic;

namespace ViModManager.Views;

/// <summary>How loudly one health condition should be shown.</summary>
internal enum HealthSeverity
{
    Info,
    Warning,
    Error,
}

/// <summary>
/// One health condition with the action that resolves it. Home and the Health tab render the
/// same items, so wording, counts and actions can never drift apart.
/// </summary>
internal sealed record HealthIssue(
    string Text,
    string ActionLabel,
    Action Action,
    HealthSeverity Severity)
{
    public bool IsWarning => Severity != HealthSeverity.Info;
}

/// <summary>A point-in-time view of workspace health. All values come from local state.</summary>
internal sealed record HealthSnapshot(
    int DriftedMods,
    int DriftedFiles,
    int MissingArchives,
    int Overlaps,
    int TrashCount,
    long TrashBytes,
    int Duplicates,
    int DeployedDisabled,
    int EnabledPending,
    int RequirementWarnings,
    IReadOnlyList<HealthIssue> Issues)
{
    public bool IsClean => Issues.Count == 0;
}
