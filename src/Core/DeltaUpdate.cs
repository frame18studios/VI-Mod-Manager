using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ViModManager.Core;

/// <summary>One copy-from-source or literal-bytes operation in a delta.</summary>
public sealed class DeltaChunk
{
    /// <summary>Offset in the source file, or -1 when <see cref="Data"/> carries literal bytes.</summary>
    public long CopyOffset { get; set; } = -1;

    public int Length { get; set; }

    /// <summary>Base64 literal bytes, used only when <see cref="CopyOffset"/> is negative.</summary>
    public string? Data { get; set; }
}

/// <summary>
/// A format-agnostic binary delta between two opaque package files. It never interprets either
/// file: unchanged 64 KiB blocks are copied from the verified source, changed blocks are literal.
/// Applying verifies the source before writing and the result before replacing the output.
/// </summary>
public sealed class DeltaDocument
{
    public int Version { get; set; } = DeltaUpdate.CurrentVersion;
    public string SourceSha256 { get; set; } = "";
    public string ResultSha256 { get; set; } = "";
    public long SourceLength { get; set; }
    public long ResultLength { get; set; }
    public int BlockSize { get; set; } = DeltaUpdate.DefaultBlockSize;
    public string CreatedAt { get; set; } = "";
    public List<DeltaChunk> Chunks { get; set; } = new();
}

public static class DeltaUpdate
{
    public const string Extension = ".vmmdelta";
    public const int CurrentVersion = 1;
    public const int DefaultBlockSize = 64 * 1024;
    private const int MaxChunks = 4_000_000;

    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = false,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>Builds a delta from an existing source file to a new result file.</summary>
    public static DeltaDocument Build(string sourcePath, string resultPath, int blockSize = DefaultBlockSize)
    {
        string source = Path.GetFullPath(sourcePath);
        string result = Path.GetFullPath(resultPath);
        if (!File.Exists(source))
        {
            throw new FileNotFoundException("The delta source file is missing.", source);
        }

        if (!File.Exists(result))
        {
            throw new FileNotFoundException("The delta result file is missing.", result);
        }

        blockSize = Math.Clamp(blockSize, 4096, 4 * 1024 * 1024);
        var sourceBlocks = new Dictionary<string, long>(StringComparer.Ordinal);
        using (var sourceStream = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var block = new byte[blockSize];
            long offset = 0;
            int read;
            while ((read = sourceStream.Read(block, 0, block.Length)) > 0)
            {
                string key = Convert.ToHexString(SHA256.HashData(block.AsSpan(0, read)));
                sourceBlocks.TryAdd(key + ":" + read, offset);
                offset += read;
            }
        }

        var document = new DeltaDocument
        {
            SourceSha256 = Hashing.Sha256File(source),
            ResultSha256 = Hashing.Sha256File(result),
            SourceLength = new FileInfo(source).Length,
            ResultLength = new FileInfo(result).Length,
            BlockSize = blockSize,
            CreatedAt = DateTimeOffset.UtcNow.ToString("O"),
        };

        using (var resultStream = new FileStream(result, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var block = new byte[blockSize];
            int read;
            while ((read = resultStream.Read(block, 0, block.Length)) > 0)
            {
                if (document.Chunks.Count >= MaxChunks)
                {
                    throw new PackageException("That pair of files produces too many delta chunks.");
                }

                string key = Convert.ToHexString(SHA256.HashData(block.AsSpan(0, read))) + ":" + read;
                if (sourceBlocks.TryGetValue(key, out long offset))
                {
                    document.Chunks.Add(new DeltaChunk { CopyOffset = offset, Length = read });
                }
                else
                {
                    document.Chunks.Add(new DeltaChunk
                    {
                        CopyOffset = -1,
                        Length = read,
                        Data = Convert.ToBase64String(block, 0, read),
                    });
                }
            }
        }

        return document;
    }

    public static string Write(string path, DeltaDocument document)
    {
        if (!string.Equals(Path.GetExtension(path), Extension, StringComparison.OrdinalIgnoreCase))
        {
            throw new PackageException($"A delta must end in {Extension}.");
        }

        string full = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        string temporary = full + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(document, JsonOptions));
            File.Move(temporary, full, overwrite: true);
        }
        finally
        {
            TryDelete(temporary);
        }

        return full;
    }

    public static DeltaDocument Read(string path)
    {
        string full = Path.GetFullPath(path);
        if (!File.Exists(full))
        {
            throw new PackageException("That delta file does not exist.");
        }

        if (!string.Equals(Path.GetExtension(full), Extension, StringComparison.OrdinalIgnoreCase))
        {
            throw new PackageException($"Choose a {Extension} file.");
        }

        DeltaDocument? document;
        try
        {
            document = JsonSerializer.Deserialize<DeltaDocument>(File.ReadAllText(full), JsonOptions);
        }
        catch (JsonException)
        {
            throw new PackageException("That delta file is not readable.");
        }

        if (document is null || document.Version != CurrentVersion)
        {
            throw new PackageException("That delta uses an unsupported version.");
        }

        if (document.Chunks.Count > MaxChunks)
        {
            throw new PackageException("That delta has too many chunks.");
        }

        return document;
    }

    /// <summary>
    /// Reconstructs the result from the verified source and the delta. The output is written to a
    /// temporary file, hashed, and only then moved into place. Nothing is overwritten on failure.
    /// </summary>
    public static void Apply(string sourcePath, string deltaPath, string outputPath)
    {
        string source = Path.GetFullPath(sourcePath);
        if (!File.Exists(source))
        {
            throw new PackageException("The source file for this delta is missing.");
        }

        DeltaDocument document = Read(deltaPath);
        if (new FileInfo(source).Length != document.SourceLength)
        {
            throw new PackageException("The source file length does not match the delta.");
        }

        string actualSource = Hashing.Sha256File(source);
        if (!string.Equals(actualSource, document.SourceSha256, StringComparison.OrdinalIgnoreCase))
        {
            throw new PackageException("The source file does not match the delta's SHA-256.");
        }

        string output = Path.GetFullPath(outputPath);
        string? directory = Path.GetDirectoryName(output);
        if (directory is null)
        {
            throw new PackageException("The output path is incomplete.");
        }

        Directory.CreateDirectory(directory);
        string temporary = Path.Combine(directory, "." + Path.GetFileName(output) + "." + Guid.NewGuid().ToString("N") + ".tmp");

        try
        {
            using (var sourceStream = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (var outputStream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                foreach (DeltaChunk chunk in document.Chunks)
                {
                    if (chunk.Length <= 0)
                    {
                        throw new PackageException("The delta contains an empty chunk.");
                    }

                    var buffer = new byte[chunk.Length];
                    if (chunk.CopyOffset >= 0)
                    {
                        if (chunk.CopyOffset + chunk.Length > sourceStream.Length)
                        {
                            throw new PackageException("The delta reads outside the source file.");
                        }

                        sourceStream.Position = chunk.CopyOffset;
                        sourceStream.ReadExactly(buffer, 0, chunk.Length);
                    }
                    else
                    {
                        if (chunk.Data is null)
                        {
                            throw new PackageException("The delta contains a literal chunk without data.");
                        }

                        byte[] data;
                        try
                        {
                            data = Convert.FromBase64String(chunk.Data);
                        }
                        catch (FormatException)
                        {
                            throw new PackageException("The delta contains invalid literal data.");
                        }

                        if (data.Length != chunk.Length)
                        {
                            throw new PackageException("The delta contains a literal chunk with the wrong length.");
                        }

                        buffer = data;
                    }

                    outputStream.Write(buffer, 0, buffer.Length);
                }
            }

            if (new FileInfo(temporary).Length != document.ResultLength)
            {
                throw new PackageException("The rebuilt file length does not match the delta.");
            }

            string actualResult = Hashing.Sha256File(temporary);
            if (!string.Equals(actualResult, document.ResultSha256, StringComparison.OrdinalIgnoreCase))
            {
                throw new PackageException("The rebuilt file does not match the delta's result SHA-256.");
            }

            File.Move(temporary, output, overwrite: true);
        }
        finally
        {
            TryDelete(temporary);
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
            // Staging cleanup must not mask the real result.
        }
    }
}
