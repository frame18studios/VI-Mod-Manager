using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using ViModManager.Models;

namespace ViModManager.Core;

/// <summary>Byte-identical packages that can share one physical archive.</summary>
public sealed record PackageDuplicateGroup(
    string Sha256,
    long BytesEach,
    long ReclaimableBytes,
    IReadOnlyList<string> ModIds,
    IReadOnlyList<string> PackageNames);

/// <summary>One duplicate archive that now shares the canonical archive's bytes.</summary>
public sealed record PackageCompactLink(string DuplicatePath, string CanonicalPath, string Hash);

/// <summary>Outcome of an explicit library deduplication pass.</summary>
public sealed record PackageCompactResult(
    int Linked,
    long ReclaimedBytes,
    IReadOnlyList<string> Errors,
    IReadOnlyList<PackageCompactLink>? Links = null);

/// <summary>
/// Replaces duplicate package archives with hard links after re-hashing the bytes. This changes
/// only the private library folder; target deployments and package records keep their own names.
/// Nothing is linked unless the caller opts in, and a mismatched or locked file is left untouched.
/// </summary>
public sealed class LibraryCompactor
{
    private readonly string _modsDir;
    private readonly Func<string, string, bool> _createHardLink;
    private readonly Func<string, string, bool> _sameFile;

    public static bool PlatformSupported => OperatingSystem.IsWindows();

    public LibraryCompactor(
        string modsDir,
        Func<string, string, bool>? createHardLink = null,
        Func<string, string, bool>? sameFile = null)
    {
        _modsDir = Path.GetFullPath(modsDir);
        _createHardLink = createHardLink ?? (PlatformSupported ? WindowsCreateHardLink : static (_, _) => false);
        _sameFile = sameFile ?? (PlatformSupported ? WindowsSameFile : static (_, _) => false);
    }

    /// <summary>Groups packages by recorded SHA-256 and actual archive length.</summary>
    public IReadOnlyList<PackageDuplicateGroup> Analyze(IEnumerable<ModRecord> mods)
    {
        var groups = BuildCandidates(mods)
            .GroupBy(candidate => (candidate.Hash, candidate.Length))
            .Where(group => group.Count() > 1)
            .OrderByDescending(group => group.Key.Length)
            .ThenBy(group => group.Key.Hash, StringComparer.Ordinal);

        var result = new List<PackageDuplicateGroup>();
        foreach (var group in groups)
        {
            var candidates = group
                .GroupBy(candidate => candidate.Path, StringComparer.OrdinalIgnoreCase)
                .Select(byPath => byPath.First())
                .ToList();
            if (candidates.Count < 2)
            {
                continue;
            }

            result.Add(new PackageDuplicateGroup(
                group.Key.Hash,
                group.Key.Length,
                group.Key.Length * (candidates.Count - 1),
                candidates.Select(candidate => candidate.Mod.Id).ToList(),
                candidates.Select(candidate => Path.GetFileName(candidate.Path)).ToList()));
        }

        return result;
    }

    /// <summary>
    /// Links each verified duplicate to the first archive in its group whose bytes still match the
    /// recorded hash. A failed link never removes the original duplicate.
    /// </summary>
    public PackageCompactResult Compact(IEnumerable<ModRecord> mods, Action<string, string>? beforeReplace = null)
    {
        var errors = new List<string>();
        int linked = 0;
        long reclaimed = 0;
        var links = new List<PackageCompactLink>();

        foreach (var group in BuildCandidates(mods)
                     .GroupBy(candidate => (candidate.Hash, candidate.Length))
                     .Where(group => group.Count() > 1))
        {
            var candidates = group
                .GroupBy(candidate => candidate.Path, StringComparer.OrdinalIgnoreCase)
                .Select(byPath => byPath.First())
                .ToList();
            var valid = candidates.Where(MatchesRecord).ToList();
            if (valid.Count < 2)
            {
                errors.Add($"Skipped {Path.GetFileName(candidates[0].Path)}: its archive no longer matches the recorded SHA-256.");
                continue;
            }

            var canonical = valid[0];
            foreach (var duplicate in candidates.Where(candidate => !ReferenceEquals(candidate, canonical)))
            {
                string name = Path.GetFileName(duplicate.Path);
                if (_sameFile(canonical.Path, duplicate.Path))
                {
                    continue;
                }

                if (!MatchesRecord(duplicate))
                {
                    errors.Add($"Skipped {name}: its archive no longer matches the recorded SHA-256.");
                    continue;
                }

                string staged = Path.Combine(_modsDir, $".vimm-dedupe-{Guid.NewGuid():N}.tmp");
                try
                {
                    if (!_createHardLink(staged, canonical.Path))
                    {
                        throw new IOException("hard links are not available on this volume");
                    }

                    if (new FileInfo(staged).Length != canonical.Length
                        || !string.Equals(Hashing.Sha256File(staged), canonical.Hash, StringComparison.OrdinalIgnoreCase))
                    {
                        throw new PackageException("the staged link did not match the verified archive");
                    }

                    if (!MatchesRecord(duplicate))
                    {
                        throw new PackageException("the duplicate changed during compaction");
                    }

                    // Give the caller a chance to snapshot originals before replacement. A failed
                    // callback aborts this duplicate; nothing has been moved over it yet.
                    beforeReplace?.Invoke(duplicate.Path, canonical.Path);

                    File.Move(staged, duplicate.Path, true);
                    linked++;
                    reclaimed += canonical.Length;
                    links.Add(new PackageCompactLink(duplicate.Path, canonical.Path, canonical.Hash));
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
                    or NotSupportedException or PackageException)
                {
                    errors.Add($"Skipped {name}: {exception.Message}");
                }
                finally
                {
                    TryDelete(staged);
                }
            }
        }

        return new PackageCompactResult(linked, reclaimed, errors, links);
    }

    private List<Candidate> BuildCandidates(IEnumerable<ModRecord> mods)
    {
        var result = new List<Candidate>();
        foreach (ModRecord mod in mods)
        {
            string hash = (mod.Sha256 ?? "").Trim().ToLowerInvariant();
            if (hash.Length != 64 || hash.Any(character => !Uri.IsHexDigit(character)))
            {
                continue;
            }

            string path;
            try
            {
                string safe = Paths.SafeRelative(mod.Package);
                path = Path.Combine(_modsDir, safe.Replace('/', Path.DirectorySeparatorChar));
            }
            catch (PackageException)
            {
                continue;
            }

            if (!File.Exists(path))
            {
                continue;
            }

            try
            {
                long length = new FileInfo(path).Length;
                result.Add(new Candidate(mod, path, hash, length));
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // An unreadable archive is left exactly where it is.
            }
        }

        return result;
    }

    private static bool MatchesRecord(Candidate candidate)
    {
        try
        {
            if (!File.Exists(candidate.Path) || new FileInfo(candidate.Path).Length != candidate.Length)
            {
                return false;
            }

            return string.Equals(Hashing.Sha256File(candidate.Path), candidate.Hash, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Never mask the compaction result with a staging cleanup failure.
        }
    }

    private sealed record Candidate(ModRecord Mod, string Path, string Hash, long Length);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateHardLink(string linkName, string existingFileName, IntPtr securityAttributes);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandle(
        SafeFileHandle file,
        out ByHandleFileInformation information);

    private static bool WindowsCreateHardLink(string link, string existing) =>
        CreateHardLink(link, existing, IntPtr.Zero);

    private static bool WindowsSameFile(string first, string second)
    {
        try
        {
            using var left = File.OpenHandle(first, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete);
            using var right = File.OpenHandle(second, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete);
            if (!GetFileInformationByHandle(left, out var leftInfo)
                || !GetFileInformationByHandle(right, out var rightInfo))
            {
                return false;
            }

            return leftInfo.VolumeSerialNumber == rightInfo.VolumeSerialNumber
                && leftInfo.FileIndexHigh == rightInfo.FileIndexHigh
                && leftInfo.FileIndexLow == rightInfo.FileIndexLow;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
            or NotSupportedException)
        {
            return false;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ByHandleFileInformation
    {
        public uint FileAttributes;
        public WinFileTime CreationTime;
        public WinFileTime LastAccessTime;
        public WinFileTime LastWriteTime;
        public uint VolumeSerialNumber;
        public uint FileSizeHigh;
        public uint FileSizeLow;
        public uint NumberOfLinks;
        public uint FileIndexHigh;
        public uint FileIndexLow;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WinFileTime
    {
        public uint Low;
        public uint High;
    }
}
