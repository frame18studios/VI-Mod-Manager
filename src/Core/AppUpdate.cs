using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;

namespace ViModManager.Core;

/// <summary>What a candidate executable actually is, before it replaces anything.</summary>
public sealed record AppUpdateCandidate(
    string Path,
    string Version,
    string Sha256,
    long Bytes,
    bool LooksLikeOurApp,
    string Detail);

/// <summary>A reviewed file swap: which EXE is running, which one replaces it, and what is kept.</summary>
public sealed record AppUpdateSwapPlan(
    string CurrentExe,
    string NewExe,
    string BackupExe,
    bool CanApply,
    string Detail);

/// <summary>
/// Manual, verified update of the desktop EXE. It never downloads anything, never runs in the
/// background and never touches the data root: settings, mods, profiles and backups live outside
/// the executable, so a replaced build reads them unchanged. The running EXE is renamed first and
/// kept as a rollback copy until the new build starts.
/// </summary>
public static class AppUpdate
{
    public const string ProductName = "VI Mod Manager";
    public const string ExeName = "ViModManager.exe";

    public static AppUpdateCandidate Inspect(string path)
    {
        string full = Path.GetFullPath(path);
        if (!File.Exists(full))
        {
            throw new FileNotFoundException("That file does not exist.");
        }

        if (!string.Equals(Path.GetExtension(full), ".exe", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Choose a Windows .exe build.");
        }

        byte[] header = new byte[2];
        using (var stream = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        {
            if (stream.Read(header, 0, 2) < 2)
            {
                throw new InvalidOperationException("That file is too small to be an executable.");
            }
        }

        if (header[0] != (byte)'M' || header[1] != (byte)'Z')
        {
            throw new InvalidOperationException("That file is not a Windows executable.");
        }

        FileVersionInfo info = FileVersionInfo.GetVersionInfo(full);
        string product = info.ProductName?.Trim() ?? "";
        string original = info.OriginalFilename?.Trim() ?? "";
        string description = info.FileDescription?.Trim() ?? "";
        string version = (info.ProductVersion ?? info.FileVersion ?? "").Trim();
        bool looksLikeOurs = product.Contains(ProductName, StringComparison.OrdinalIgnoreCase)
            || original.Contains("ViModManager", StringComparison.OrdinalIgnoreCase)
            || description.Contains(ProductName, StringComparison.OrdinalIgnoreCase)
            || description.Contains("Mod Manager", StringComparison.OrdinalIgnoreCase);

        var detail = new StringBuilder();
        detail.Append(product.Length == 0 ? "No product name" : product);
        if (version.Length > 0)
        {
            detail.Append(" · ").Append(version);
        }

        if (original.Length > 0)
        {
            detail.Append(" · ").Append(original);
        }

        long bytes = new FileInfo(full).Length;
        string sha = Hashing.Sha256File(full);
        return new AppUpdateCandidate(full, version, sha, bytes, looksLikeOurs, detail.ToString());
    }

    public static AppUpdateSwapPlan Plan(string currentExe, string newExe)
    {
        string current = Path.GetFullPath(currentExe);
        string candidate = Path.GetFullPath(newExe);
        string folder = Path.GetDirectoryName(current) ?? "";

        if (!File.Exists(current))
        {
            return new AppUpdateSwapPlan(current, candidate, "", false,
                "The running executable was not found.");
        }

        if (!File.Exists(candidate))
        {
            return new AppUpdateSwapPlan(current, candidate, "", false,
                "The chosen build no longer exists.");
        }

        if (string.Equals(current, candidate, StringComparison.OrdinalIgnoreCase))
        {
            return new AppUpdateSwapPlan(current, candidate, "", false,
                "That is the build that is already running.");
        }

        if (string.Equals(Path.GetFileName(current), "dotnet.exe", StringComparison.OrdinalIgnoreCase))
        {
            return new AppUpdateSwapPlan(current, candidate, "", false,
                "This session runs from the .NET host, not a published EXE. Run the published build to update it.");
        }

        if (folder.Length == 0)
        {
            return new AppUpdateSwapPlan(current, candidate, "", false, "The EXE folder is unknown.");
        }

        string backup = Path.Combine(
            folder,
            Path.GetFileNameWithoutExtension(current)
            + ".old-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".exe");
        if (File.Exists(backup))
        {
            return new AppUpdateSwapPlan(current, candidate, backup, false,
                "A rollback copy already exists at " + backup + ".");
        }

        try
        {
            string probe = Path.Combine(folder, ".vimm-update-probe-" + Guid.NewGuid().ToString("N"));
            File.WriteAllText(probe, "probe");
            File.Delete(probe);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return new AppUpdateSwapPlan(current, candidate, backup, false,
                "The app folder is not writable: " + exception.Message);
        }

        return new AppUpdateSwapPlan(current, candidate, backup, true,
            "Ready: the current build is kept as a rollback copy.");
    }

    /// <summary>
    /// Renames the running EXE (Windows allows this) and copies the new build into its place.
    /// If the copy fails, the rename is rolled back and nothing changes.
    /// </summary>
    public static void Swap(AppUpdateSwapPlan plan)
    {
        if (!plan.CanApply)
        {
            throw new InvalidOperationException(plan.Detail);
        }

        File.Move(plan.CurrentExe, plan.BackupExe);
        try
        {
            File.Copy(plan.NewExe, plan.CurrentExe, overwrite: false);
        }
        catch
        {
            try
            {
                if (!File.Exists(plan.CurrentExe) && File.Exists(plan.BackupExe))
                {
                    File.Move(plan.BackupExe, plan.CurrentExe);
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // The rollback copy is still on disk under its own name.
            }

            throw;
        }
    }

    /// <summary>
    /// Starts a detached helper that waits for this process to exit (so the data-root lock is
    /// free), launches the new build, then deletes itself. Returns the script path.
    /// </summary>
    public static string StartAfterExit(int processId, string exePath)
    {
        string script = Path.Combine(Path.GetTempPath(), "vimm-restart-" + Guid.NewGuid().ToString("N") + ".cmd");
        string content =
            "@echo off\r\n"
            + "setlocal\r\n"
            + ":wait\r\n"
            + $"tasklist /FI \"PID eq {processId}\" 2>nul | find \"{processId}\" >nul\r\n"
            + "if not errorlevel 1 (\r\n"
            + "  timeout /t 1 /nobreak >nul\r\n"
            + "  goto wait\r\n"
            + ")\r\n"
            + $"start \"\" \"{exePath}\"\r\n"
            + "del \"%~f0\"\r\n";
        File.WriteAllText(script, content, Encoding.ASCII);

        var start = new ProcessStartInfo
        {
            FileName = "cmd.exe",
            Arguments = "/c \"" + script + "\"",
            UseShellExecute = false,
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden,
            WorkingDirectory = Path.GetDirectoryName(exePath) ?? Path.GetTempPath(),
        };
        Process.Start(start)?.Dispose();
        return script;
    }

    /// <summary>Reads a SHA256SUMS-style file and returns the hash for a file name, if listed.</summary>
    public static string? HashFor(string checksumText, string fileName)
    {
        foreach (string raw in (checksumText ?? "").Split('\n'))
        {
            string line = raw.Trim();
            if (line.Length == 0)
            {
                continue;
            }

            string[] parts = line.Split(new[] { ' ', '\t', '*' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 2
                && string.Equals(parts[^1].TrimStart('*'), fileName, StringComparison.OrdinalIgnoreCase))
            {
                return parts[0];
            }
        }

        return null;
    }
}
