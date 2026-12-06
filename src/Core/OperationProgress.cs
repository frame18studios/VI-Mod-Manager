using System;
using System.Diagnostics;

namespace ViModManager.Core;

/// <summary>
/// A reusable progress report for long local operations. Nothing is transmitted; it is delivered
/// only to an in-process <see cref="IProgress{T}"/> observer.
/// </summary>
public sealed record OperationProgress(
    string Operation,
    string Stage,
    int Current,
    int Total,
    string Message,
    long BytesProcessed = 0,
    long TotalBytes = 0,
    TimeSpan Elapsed = default,
    TimeSpan? EstimatedRemaining = null)
{
    /// <summary>0..1 completion. Unknown totals report 0 until at least one item is done.</summary>
    public double Fraction
    {
        get
        {
            if (Total > 0)
            {
                return Math.Clamp((double)Current / Total, 0, 1);
            }

            if (TotalBytes > 0)
            {
                return Math.Clamp((double)BytesProcessed / TotalBytes, 0, 1);
            }

            return Current <= 0 ? 0 : 1;
        }
    }

    /// <summary>Linear ETA from elapsed time and completed work; null until there is progress.</summary>
    public static TimeSpan? EstimateRemaining(int current, int total, TimeSpan elapsed)
    {
        if (current <= 0 || total <= 0 || elapsed <= TimeSpan.Zero || current >= total)
        {
            return current >= total ? TimeSpan.Zero : null;
        }

        double perUnit = elapsed.TotalSeconds / current;
        double remaining = perUnit * (total - current);
        return TimeSpan.FromSeconds(Math.Max(0, remaining));
    }

    public static TimeSpan? EstimateRemaining(long done, long total, TimeSpan elapsed)
    {
        if (done <= 0 || total <= 0 || elapsed <= TimeSpan.Zero || done >= total)
        {
            return done >= total ? TimeSpan.Zero : null;
        }

        double perUnit = elapsed.TotalSeconds / done;
        return TimeSpan.FromSeconds(Math.Max(0, perUnit * (total - done)));
    }
}

/// <summary>Convenience wrapper around <see cref="IProgress{T}"/> with a stopwatch.</summary>
public sealed class ProgressReporter
{
    private readonly string _operation;
    private readonly IProgress<OperationProgress>? _progress;
    private readonly Stopwatch _watch = Stopwatch.StartNew();

    public ProgressReporter(string operation, IProgress<OperationProgress>? progress)
    {
        _operation = operation;
        _progress = progress;
    }

    public TimeSpan Elapsed => _watch.Elapsed;

    public void Report(
        string stage,
        int current,
        int total,
        string message,
        long bytesProcessed = 0,
        long totalBytes = 0)
    {
        _progress?.Report(new OperationProgress(
            _operation,
            stage,
            current,
            total,
            message,
            bytesProcessed,
            totalBytes,
            _watch.Elapsed,
            OperationProgress.EstimateRemaining(current, total, _watch.Elapsed)));
    }
}
