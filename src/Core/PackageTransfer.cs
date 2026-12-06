using System;
using System.IO;
using System.Linq;

namespace ViModManager.Core;

/// <summary>
/// How a package archive reached the library. <see cref="BytesTransferred"/> is the delta size when
/// one was used, otherwise the full archive size. <see cref="Fallback"/> explains why the full copy
/// was used, and is null for a delta transfer.
/// </summary>
public sealed record PackageTransferResult(
    string Path,
    bool UsedDelta,
    long BytesTransferred,
    long FullBytes,
    int Chunks,
    int CopiedChunks,
    int LiteralChunks,
    string? Fallback);

/// <summary>
/// Stores a new package archive beside the archive it replaces. A delta between the two is built
/// and applied when it is smaller than the incoming package, so only changed blocks are written;
/// the rebuilt file is verified against the incoming SHA-256. Every other case, including a failed
/// delta, falls back to a full copy that is verified the same way.
/// </summary>
public static class PackageTransfer
{
    public static PackageTransferResult Copy(
        string incomingPath,
        string destinationPath,
        string? previousPath = null)
    {
        string incoming = Path.GetFullPath(incomingPath);
        string destination = Path.GetFullPath(destinationPath);
        string directory = Path.GetDirectoryName(destination)
            ?? throw new PackageException("The package destination is incomplete.");
        Directory.CreateDirectory(directory);

        string expected = Hashing.Sha256File(incoming);
        long fullBytes = new FileInfo(incoming).Length;
        string? previous = previousPath is { Length: > 0 } ? Path.GetFullPath(previousPath) : null;

        string? fallback = null;
        if (previous is not null
            && !string.Equals(previous, incoming, StringComparison.OrdinalIgnoreCase)
            && File.Exists(previous))
        {
            string stem = "." + Path.GetFileName(destination) + "." + Guid.NewGuid().ToString("N");
            string deltaPath = Path.Combine(directory, stem + DeltaUpdate.Extension);
            string staged = Path.Combine(directory, stem + ".tmp");
            try
            {
                DeltaDocument document = DeltaUpdate.Build(previous, incoming);
                DeltaUpdate.Write(deltaPath, document);
                long deltaBytes = new FileInfo(deltaPath).Length;

                if (!string.Equals(document.ResultSha256, expected, StringComparison.OrdinalIgnoreCase))
                {
                    fallback = "The incoming package changed while its delta was built.";
                }
                else if (deltaBytes >= fullBytes)
                {
                    fallback = "The delta would not be smaller than the package.";
                }
                else
                {
                    DeltaUpdate.Apply(previous, deltaPath, staged);
                    if (!string.Equals(Hashing.Sha256File(staged), expected, StringComparison.OrdinalIgnoreCase))
                    {
                        fallback = "The rebuilt package did not match its SHA-256.";
                    }
                    else
                    {
                        File.Move(staged, destination, overwrite: true);
                        return new PackageTransferResult(
                            destination,
                            true,
                            deltaBytes,
                            fullBytes,
                            document.Chunks.Count,
                            document.Chunks.Count(chunk => chunk.CopyOffset >= 0),
                            document.Chunks.Count(chunk => chunk.CopyOffset < 0),
                            null);
                    }
                }
            }
            catch (Exception exception)
                when (exception is PackageException or IOException or UnauthorizedAccessException)
            {
                fallback = exception.Message;
            }
            finally
            {
                TryDelete(deltaPath);
                TryDelete(staged);
            }
        }
        else
        {
            fallback = "No earlier package archive was available.";
        }

        string temporary = Path.Combine(
            directory,
            "." + Path.GetFileName(destination) + "." + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            string written = Hashing.CopyFileWithHash(incoming, temporary);
            if (!string.Equals(written, expected, StringComparison.OrdinalIgnoreCase))
            {
                throw new PackageException("The copied package did not match its SHA-256.");
            }

            File.Move(temporary, destination, overwrite: true);
        }
        finally
        {
            TryDelete(temporary);
        }

        return new PackageTransferResult(
            destination,
            false,
            fullBytes,
            fullBytes,
            0,
            0,
            0,
            fallback);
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
            // Staging cleanup must not mask the transfer result.
        }
    }
}
