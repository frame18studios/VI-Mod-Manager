using System;
using System.IO;
using System.Linq;
using System.Threading;
using SharpCompress.Archives;
using SharpCompress.Readers;

namespace ViModManager.Core;

public enum ArchiveKind
{
    Zip,
    SevenZip,
    Rar,
    Other,
}

/// <summary>
/// Container detection and extraction for the formats the package layer cannot read directly.
/// Everything is streamed and path-checked. Payload sizes are not capped: free space is checked
/// against the archive's declared uncompressed size before extraction, so a large mod is refused
/// only when the destination volume genuinely cannot hold it.
/// </summary>
public static class Archives
{
    public static ArchiveKind Detect(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            Span<byte> head = stackalloc byte[8];
            int read = stream.Read(head);
            if (read >= 4
                && head[0] == (byte)'P' && head[1] == (byte)'K'
                && head[2] is 3 or 5 or 7 && head[3] is 4 or 6 or 8)
            {
                return ArchiveKind.Zip;
            }

            if (read >= 6
                && head[0] == 0x37 && head[1] == 0x7A && head[2] == 0xBC
                && head[3] == 0xAF && head[4] == 0x27 && head[5] == 0x1C)
            {
                return ArchiveKind.SevenZip;
            }

            if (read >= 7
                && head[0] == (byte)'R' && head[1] == (byte)'a' && head[2] == (byte)'r' && head[3] == (byte)'!'
                && head[4] == 0x1A && head[5] == 0x07)
            {
                return ArchiveKind.Rar;
            }

            return ArchiveKind.Other;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return ArchiveKind.Other;
        }
    }

    public static string Label(ArchiveKind kind) => kind switch
    {
        ArchiveKind.Zip => "ZIP",
        ArchiveKind.SevenZip => "7z",
        ArchiveKind.Rar => "RAR",
        _ => "file",
    };

    /// <summary>Extracts every safe file entry into <paramref name="destination"/>.</summary>
    public static void ExtractTo(string archivePath, string destination, CancellationToken cancellationToken = default)
    {
        if (!File.Exists(archivePath))
        {
            throw new PackageException("Archive file not found.");
        }

        Directory.CreateDirectory(destination);

        try
        {
            using IArchive archive = ArchiveFactory.OpenArchive(archivePath, new ReaderOptions());
            var entries = archive.Entries.Where(entry => !entry.IsDirectory).ToList();
            long expectedBytes = 0;
            foreach (var entry in entries)
            {
                long size = Math.Max(0, entry.Size);
                expectedBytes = size > long.MaxValue - expectedBytes ? long.MaxValue : expectedBytes + size;
            }

            EnsureFreeSpace(destination, expectedBytes);

            int count = 0;
            foreach (IArchiveEntry entry in entries)
            {
                cancellationToken.ThrowIfCancellationRequested();

                string key = (entry.Key ?? "").Replace('\\', '/').Trim();
                if (key.Length == 0)
                {
                    continue;
                }

                string safe;
                try
                {
                    safe = Paths.SafeRelative(key);
                }
                catch (PackageException)
                {
                    // An entry that would escape the folder is skipped, not extracted.
                    continue;
                }

                string target;
                try
                {
                    target = Paths.ResolveWithin(destination, safe);
                }
                catch (PackageException)
                {
                    // An entry that would escape the folder is skipped, not extracted.
                    continue;
                }

                Directory.CreateDirectory(Path.GetDirectoryName(target)!);

                using Stream input = entry.OpenEntryStream();
                using var output = new FileStream(target, FileMode.Create, FileAccess.Write, FileShare.None);
                var buffer = new byte[81920];
                int read;
                while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    output.Write(buffer, 0, read);
                }

                output.Flush(true);
                count++;
            }

            if (count == 0)
            {
                throw new PackageException("That archive is empty.");
            }
        }
        catch (PackageException)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (IOException exception)
        {
            throw new PackageException(
                "The destination volume ran out of space or became unavailable while unpacking: "
                + exception.Message);
        }
        catch (Exception exception)
        {
            throw new PackageException(
                $"That archive could not be unpacked: {exception.Message} "
                + "It may be password-protected, split across volumes, or use an unsupported codec.");
        }
    }

    /// <summary>
    /// Checks the destination volume instead of imposing an expanded-size ceiling. Archives that
    /// under-report their size still fail naturally with a clear I/O error, never a silent cap.
    /// </summary>
    private static void EnsureFreeSpace(string destination, long expectedBytes)
    {
        try
        {
            string root = Path.GetPathRoot(Path.GetFullPath(destination)) ?? destination;
            long available = new DriveInfo(root).AvailableFreeSpace;
            long headroom = ModManager.FreeSpaceHeadroomBytes;
            long required = expectedBytes > long.MaxValue - headroom ? long.MaxValue : expectedBytes + headroom;
            if (available < required)
            {
                throw new PackageException(
                    $"Not enough free space to unpack this archive: need {PackageFetcher.FormatBytes(required)}, "
                    + $"but only {PackageFetcher.FormatBytes(available)} is available on {root}.");
            }
        }
        catch (PackageException)
        {
            throw;
        }
        catch (Exception exception) when (exception is ArgumentException or IOException or UnauthorizedAccessException)
        {
            // An unmeasurable volume is allowed through; the stream itself will report a real failure.
        }
    }
}
