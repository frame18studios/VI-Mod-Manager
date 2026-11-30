using System.Collections.Generic;

namespace ViModManager.Core;

/// <summary>One deployed file compared with the bytes its package recorded.</summary>
/// <remarks>
/// States: <c>ok</c>, <c>missing</c>, <c>modified</c>, <c>unreadable</c> (the target exists but
/// could not be read) and <c>owned</c> (a higher-priority package currently owns the destination,
/// so its bytes are not this package's to check).
/// </remarks>
public sealed record InstalledFileStatus(string Destination, string State);

/// <summary>Disk used by the manager's own folders. Read-only; no file is touched.</summary>
public sealed record StorageUsage(
    int Packages,
    int BackupBlobs,
    long ModsBytes,
    long BackupsBytes,
    long PayloadBytes);

/// <summary>Read-only result of comparing a deployment with the current target folder.</summary>
public sealed record DeploymentAudit(
    int Verified,
    int Missing,
    int Modified,
    int Unreadable,
    int OwnedByAnother,
    IReadOnlyList<InstalledFileStatus> Files)
{
    public bool IsClean => Missing == 0 && Modified == 0 && Unreadable == 0;

    /// <summary>Files a repair pass can restore from the package.</summary>
    public int NeedsRepair => Missing + Modified;
}
