using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace ViModManager.Core;

/// <summary>Result of building a local release package.</summary>
public sealed record ReleasePackageResult(
    string PackagePath,
    string ChecksumPath,
    string ManifestPath,
    long PackageBytes,
    string PackageSha256,
    string SigningStatus);

/// <summary>Result of verifying a release package against its checksum manifest.</summary>
public sealed record ReleaseVerifyResult(
    bool ChecksumsMatch,
    bool Signed,
    IReadOnlyList<string> Problems);

/// <summary>
/// Local, offline release packaging. Builds a ZIP of the shipped artifacts plus a SHA-256 checksum
/// manifest and a release manifest. It produces **unsigned** artifacts and verifies checksums;
/// cryptographic signing is delegated to an external signer (see <see cref="ReleaseSigning"/>),
/// because no signing key or network service is available inside the app. Nothing is uploaded.
/// </summary>
public static class ReleasePackaging
{
    public const string ChecksumFileName = "SHA256SUMS.txt";
    public const string ManifestFileName = "RELEASE-MANIFEST.json";

    public static ReleasePackageResult Pack(
        IEnumerable<string> artifacts,
        string outputDirectory,
        string packageName,
        string version,
        string signingStatus = ReleaseSigning.UnsignedStatus)
    {
        string outDir = Path.GetFullPath(outputDirectory);
        Directory.CreateDirectory(outDir);

        var sources = artifacts
            .Where(File.Exists)
            .Select(Path.GetFullPath)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (sources.Count == 0)
        {
            throw new ArgumentException("No artifacts to pack.", nameof(artifacts));
        }

        string safeName = packageName.Replace(' ', '-');
        string packagePath = Path.Combine(outDir, $"{safeName}-{version}.zip");
        string checksumPath = Path.Combine(outDir, ChecksumFileName);
        string manifestPath = Path.Combine(outDir, ManifestFileName);

        // 1. package zip (top-level files; no path escape)
        if (File.Exists(packagePath))
        {
            File.Delete(packagePath);
        }

        using (var packageStream = new FileStream(packagePath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        using (var archive = new ZipArchive(packageStream, ZipArchiveMode.Create))
        {
            foreach (string source in sources)
            {
                string entryName = Path.GetFileName(source);
                ZipArchiveEntry entry = archive.CreateEntry(entryName);
                using var input = File.OpenRead(source);
                using var output = entry.Open();
                input.CopyTo(output);
            }
        }

        // 2. checksum manifest over shipped artifacts + the package
        var checksums = new List<(string Name, string Hash)>();
        foreach (string source in sources)
        {
            checksums.Add((Path.GetFileName(source), Sha256File(source)));
        }

        string packageHash = Sha256File(packagePath);
        checksums.Add((Path.GetFileName(packagePath), packageHash));

        var checksumText = new StringBuilder();
        foreach (var (name, hash) in checksums.OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase))
        {
            checksumText.Append(hash).Append("  ").Append(name).Append('\n');
        }

        File.WriteAllText(checksumPath, checksumText.ToString(), new UTF8Encoding(false));

        // 3. release manifest
        var manifest = new
        {
            name = packageName,
            version,
            generatedAt = DateTimeOffset.UtcNow.ToString("o"),
            package = Path.GetFileName(packagePath),
            packageSha256 = packageHash,
            checksumFile = ChecksumFileName,
            artifacts = checksums.Select(c => c.Name).OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList(),
            appVersion = version,
            signed = false,
            signingStatus,
            noTelemetry = true,
            noAutoUpdater = true,
            noPackageExecution = true,
            noPrivilegeEscalation = true,
        };
        File.WriteAllText(
            manifestPath,
            JsonSerializer.Serialize(manifest, new JsonSerializerOptions { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase }),
            new UTF8Encoding(false));

        long packageBytes = new FileInfo(packagePath).Length;
        return new ReleasePackageResult(
            packagePath,
            checksumPath,
            manifestPath,
            packageBytes,
            packageHash,
            signingStatus);
    }

    /// <summary>Verifies a package against a SHA256SUMS.txt produced by <see cref="Pack"/>.</summary>
    public static ReleaseVerifyResult Verify(string packagePath, string checksumPath, bool requireSigned = false)
    {
        var problems = new List<string>();
        string fullPackage = Path.GetFullPath(packagePath);

        if (!File.Exists(fullPackage))
        {
            problems.Add("Package is missing.");
        }

        if (!File.Exists(checksumPath))
        {
            problems.Add("Checksum manifest is missing.");
            return new ReleaseVerifyResult(false, false, problems);
        }

        string packageName = Path.GetFileName(fullPackage);
        string packageDir = Path.GetDirectoryName(fullPackage)!;
        bool checksumsMatch = true;

        foreach (string line in File.ReadAllLines(checksumPath))
        {
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            // "<hash>  <name>"
            int split = line.IndexOf("  ", StringComparison.Ordinal);
            if (split < 0)
            {
                continue;
            }

            string expected = line[..split].Trim();
            string name = line[(split + 2)..].Trim();

            // Only verify entries we can locate next to the package.
            string target = string.Equals(name, packageName, StringComparison.OrdinalIgnoreCase)
                ? fullPackage
                : Path.Combine(packageDir, name);
            if (!File.Exists(target))
            {
                // Artifact entries may live outside; only require the package itself to be present.
                if (string.Equals(name, packageName, StringComparison.OrdinalIgnoreCase))
                {
                    checksumsMatch = false;
                    problems.Add($"Missing artifact {name}.");
                }

                continue;
            }

            string actual = Sha256File(target);
            if (!string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase))
            {
                checksumsMatch = false;
                problems.Add($"Checksum mismatch for {name}.");
            }
        }

        bool signed = ReleaseSigning.IsAuthenticodeSigned(fullPackage);
        if (requireSigned && !signed)
        {
            problems.Add("Package is not cryptographically signed.");
        }

        return new ReleaseVerifyResult(checksumsMatch, signed, problems);
    }

    public static string Sha256File(string path)
    {
        using var stream = File.OpenRead(path);
        using var sha = SHA256.Create();
        return Convert.ToHexString(sha.ComputeHash(stream)).ToLowerInvariant();
    }

}
