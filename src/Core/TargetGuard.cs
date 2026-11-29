using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;

namespace ViModManager.Core;

/// <summary>Outcome of a pre-deploy safety check for a target folder.</summary>
public sealed record TargetGuardResult(bool Allowed, string Message, IReadOnlyList<string> Processes);

/// <summary>
/// Checks that a target exists, is writable, and has no running process executing from inside it.
/// The guard never kills processes, changes permissions, or writes outside the target root.
/// </summary>
public static class TargetGuard
{
    public static TargetGuardResult Check(string targetDir, IEnumerable<string>? runningProcessPaths = null)
    {
        if (string.IsNullOrWhiteSpace(targetDir))
        {
            return Deny("No target folder selected. Choose a folder before deploying.");
        }

        string root;
        try
        {
            root = Normalize(targetDir);
        }
        catch (Exception)
        {
            return Deny("That path is not valid. Choose a folder before deploying.");
        }

        if (!Directory.Exists(root))
        {
            return Deny("The target folder does not exist. Choose it again before deploying.");
        }

        if (!ProbeWritable(root))
        {
            return Deny("The target folder is read-only or protected. Choose a folder you can write to.");
        }

        var blocking = new List<string>();
        if (runningProcessPaths is null)
        {
            foreach (Process process in Processes())
            {
                try
                {
                    // 32-bit vs 64-bit module access and exited processes are simply skipped.
                    string? path = process.MainModule?.FileName;
                    if (!string.IsNullOrWhiteSpace(path) && IsWithin(root, path))
                    {
                        blocking.Add(NameOf(path));
                    }
                }
                catch (Exception)
                {
                    // Enumeration is observational; never terminate or signal a process.
                }
                finally
                {
                    try
                    {
                        process.Dispose();
                    }
                    catch (Exception)
                    {
                        // Best-effort cleanup of the snapshot handle.
                    }
                }
            }
        }
        else
        {
            foreach (string? path in runningProcessPaths)
            {
                if (!string.IsNullOrWhiteSpace(path) && IsWithin(root, path))
                {
                    blocking.Add(NameOf(path));
                }
            }
        }

        if (blocking.Count == 0)
        {
            return new TargetGuardResult(true, "Target folder is ready for deployment.", Array.Empty<string>());
        }

        string message = string.Join("\n", blocking.Select(name =>
            $"Close {name} before deploying — it is running from the target folder."));
        return new TargetGuardResult(false, message, blocking);
    }

    private static IReadOnlyList<Process> Processes()
    {
        try
        {
            return Process.GetProcesses();
        }
        catch (Exception)
        {
            return Array.Empty<Process>();
        }
    }

    /// <summary>Creates then removes a unique probe; the target root is left unchanged.</summary>
    private static bool ProbeWritable(string root)
    {
        string probe = Path.Combine(root, ".vimm-write-probe-" + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            using (new FileStream(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
            }

            return true;
        }
        catch (Exception)
        {
            return false;
        }
        finally
        {
            try
            {
                if (File.Exists(probe))
                {
                    File.Delete(probe);
                }
            }
            catch (Exception)
            {
                // Best-effort cleanup; a probe left behind does not change the guard result.
            }
        }
    }

    /// <summary>Case-insensitive comparison with a separator boundary, not a raw prefix.</summary>
    private static bool IsWithin(string root, string candidate)
    {
        try
        {
            string rootFull = Normalize(root);
            string candidateFull = Normalize(candidate);
            if (rootFull.Length == 0 || candidateFull.Length == 0)
            {
                return false;
            }

            char separator = Path.DirectorySeparatorChar;
            string rootPrefix = rootFull.TrimEnd(separator) + separator;
            string candidatePrefix = candidateFull.TrimEnd(separator) + separator;
            return candidatePrefix.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static string Normalize(string path) =>
        Path.GetFullPath(path.Replace(Path.AltDirectorySeparatorChar, Path.DirectorySeparatorChar));

    private static string NameOf(string path)
    {
        try
        {
            string name = Path.GetFileName(path);
            return name.Length == 0 ? path : name;
        }
        catch (Exception)
        {
            return path;
        }
    }

    private static TargetGuardResult Deny(string message) =>
        new(false, message, Array.Empty<string>());
}
