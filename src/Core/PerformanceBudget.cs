using System;
using System.Collections.Generic;

namespace ViModManager.Core;

/// <summary>
/// Local performance budgets. These are advisory ceilings, not hard failures: exceeding one is
/// reported so the caller can warn, show a slow-operation notice, or block only where safety
/// requires it. Nothing here changes the safety model.
/// </summary>
public sealed record PerformanceBudget(
    TimeSpan PlanTimeout,
    TimeSpan DeployTimeout,
    TimeSpan UnloadTimeout,
    TimeSpan RepairTimeout,
    TimeSpan CompactTimeout,
    long MaxDeployedBytes,
    int MaxFilesPerOperation)
{
    public static PerformanceBudget Default { get; } = new(
        PlanTimeout: TimeSpan.FromSeconds(30),
        DeployTimeout: TimeSpan.FromMinutes(5),
        UnloadTimeout: TimeSpan.FromMinutes(5),
        RepairTimeout: TimeSpan.FromMinutes(5),
        CompactTimeout: TimeSpan.FromMinutes(5),
        MaxDeployedBytes: 8L * 1024 * 1024 * 1024,
        MaxFilesPerOperation: 100_000);
}

/// <summary>Measured cost of one operation, compared against a <see cref="PerformanceBudget"/>.</summary>
public sealed record PerformanceMeasure(
    string Operation,
    TimeSpan Duration,
    long BytesProcessed,
    int FilesProcessed,
    TimeSpan Budget)
{
    public bool WithinBudget =>
        (Budget <= TimeSpan.Zero || Duration <= Budget)
        && FilesProcessed <= int.MaxValue;

    public double UtilizationRatio =>
        Budget <= TimeSpan.Zero ? 0 : Math.Clamp(Duration.TotalSeconds / Budget.TotalSeconds, 0, 1e9);
}

public sealed record BudgetCheck(
    bool WithinBudget,
    IReadOnlyList<string> Exceeded,
    PerformanceMeasure Measure);

public static class PerformanceBudgetChecker
{
    public static BudgetCheck Check(
        PerformanceMeasure measure,
        long maxDeployedBytes,
        int maxFilesPerOperation)
    {
        var exceeded = new List<string>();
        if (measure.Budget > TimeSpan.Zero && measure.Duration > measure.Budget)
        {
            exceeded.Add($"duration {measure.Duration.TotalSeconds:0.###}s exceeds {measure.Budget.TotalSeconds:0.###}s");
        }

        if (measure.BytesProcessed > maxDeployedBytes)
        {
            exceeded.Add($"bytes {measure.BytesProcessed} exceeds {maxDeployedBytes}");
        }

        if (measure.FilesProcessed > maxFilesPerOperation)
        {
            exceeded.Add($"files {measure.FilesProcessed} exceeds {maxFilesPerOperation}");
        }

        return new BudgetCheck(exceeded.Count == 0, exceeded, measure);
    }
}
