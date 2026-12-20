using System;
using System.IO;
using System.Text;

namespace ViModManager.Core;

/// <summary>
/// Last-resort crash logging. Writes the full exception (with stack trace) to
/// <c>data/logs/crash.log</c> so a UI-thread or background failure can be explained instead of
/// disappearing. Local only; nothing is uploaded.
/// </summary>
public static class CrashReporter
{
    private static readonly object Gate = new();
    private static string? _directory;

    public static void Configure(string logDirectory)
    {
        try
        {
            Directory.CreateDirectory(logDirectory);
            _directory = logDirectory;
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
            _directory = null;
        }
    }

    public static string? FilePath => _directory is null ? null : Path.Combine(_directory, "crash.log");

    public static void Report(string source, Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        AppLog.Error($"Unhandled {source} exception.", exception);

        string? path = FilePath;
        if (path is null)
        {
            return;
        }

        try
        {
            string entry = $"{DateTimeOffset.Now:O} [{source}]{Environment.NewLine}"
                + exception
                + Environment.NewLine
                + new string('-', 72)
                + Environment.NewLine;
            lock (Gate)
            {
                File.AppendAllText(path, entry, Encoding.UTF8);
            }
        }
        catch (Exception logException) when (
            logException is IOException or UnauthorizedAccessException or ArgumentException)
        {
            // A crash report must never cause another crash.
        }
    }
}
