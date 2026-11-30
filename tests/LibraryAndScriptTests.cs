using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using ViModManager.Core;
using ViModManager.Models;
using Xunit;

namespace ViModManager.Tests;

/// <summary>
/// Opt-in library deduplication and file-only script management. Both features stay inside the
/// private library or the folder the user already selected as the deployment target.
/// </summary>
public sealed class LibraryAndScriptTests : IDisposable
{
    private readonly string _root;

    public LibraryAndScriptTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "vimm-library-script-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_root))
            {
                Directory.Delete(_root, true);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Best-effort cleanup for a temp directory.
        }
    }

    [Fact]
    public void IdenticalArchivesAreGroupedAndCompactedOnlyAfterByteVerification()
    {
        ModManager manager = NewManager();
        string template = Package("template", """
        {
          "id": "duplicate",
          "name": "Duplicate",
          "files": [ { "source": "payload.bin", "destination": "payload.bin" } ]
        }
        """, ("payload.bin", new string('x', 4096)));
        string firstSource = Path.Combine(_root, "first-source.zip");
        string secondSource = Path.Combine(_root, "second-source.zip");
        File.Copy(template, firstSource);
        File.Copy(template, secondSource);

        var (first, _) = manager.ImportPackage(firstSource);
        var (second, _) = manager.ImportPackage(secondSource);
        Assert.Equal(first.Sha256, second.Sha256);

        PackageDuplicateGroup group = Assert.Single(manager.AnalyzePackageDuplicates());
        Assert.Equal(2, group.ModIds.Count);
        Assert.True(group.BytesEach > 0);
        Assert.Equal(group.BytesEach, group.ReclaimableBytes);

        // A fake linker keeps the test portable; the real Windows implementation links bytes
        // without copying, but the verification and record behavior are identical.
        var compactor = new LibraryCompactor(
            manager.ModsDir,
            static (link, existing) =>
            {
                File.Copy(existing, link, true);
                return true;
            },
            static (_, _) => false);
        PackageCompactResult result = compactor.Compact(new[] { first, second });

        Assert.Equal(1, result.Linked);
        Assert.Empty(result.Errors);
        Assert.Equal(group.BytesEach, result.ReclaimedBytes);
        Assert.Equal(first.Sha256, Hashing.Sha256File(Path.Combine(manager.ModsDir, first.Package)));
        Assert.Equal(second.Sha256, Hashing.Sha256File(Path.Combine(manager.ModsDir, second.Package)));
    }

    [Fact]
    public void WindowsHardLinkPassCanCompactRealDuplicates()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        ModManager manager = NewManager();
        string template = Package("template", """
        {
          "id": "real-link",
          "name": "Real Link",
          "files": [ { "source": "payload.bin", "destination": "payload.bin" } ]
        }
        """, ("payload.bin", "linked bytes"));
        string firstSource = Path.Combine(_root, "first-source.zip");
        string secondSource = Path.Combine(_root, "second-source.zip");
        File.Copy(template, firstSource);
        File.Copy(template, secondSource);
        var (first, _) = manager.ImportPackage(firstSource);
        var (second, _) = manager.ImportPackage(secondSource);

        PackageCompactResult result = manager.CompactPackageDuplicates();

        Assert.Equal(1, result.Linked);
        Assert.Empty(result.Errors);
        Assert.Equal(first.Sha256, Hashing.Sha256File(Path.Combine(manager.ModsDir, first.Package)));
        Assert.Equal(second.Sha256, Hashing.Sha256File(Path.Combine(manager.ModsDir, second.Package)));
    }

    [Fact]
    public void CompactionRefusesAnArchiveWhoseBytesChanged()
    {
        ModManager manager = NewManager();
        string template = Package("template", """
        {
          "id": "changed",
          "name": "Changed",
          "files": [ { "source": "payload.bin", "destination": "payload.bin" } ]
        }
        """, ("payload.bin", "same bytes"));
        string firstSource = Path.Combine(_root, "first-source.zip");
        string secondSource = Path.Combine(_root, "second-source.zip");
        File.Copy(template, firstSource);
        File.Copy(template, secondSource);

        var (first, _) = manager.ImportPackage(firstSource);
        var (second, _) = manager.ImportPackage(secondSource);
        string duplicate = Path.Combine(manager.ModsDir, second.Package);
        byte[] altered = File.ReadAllBytes(duplicate);
        altered[0] ^= 0xFF;
        File.WriteAllBytes(duplicate, altered);

        Assert.Single(manager.AnalyzePackageDuplicates());
        var compactor = new LibraryCompactor(
            manager.ModsDir,
            static (link, existing) =>
            {
                File.Copy(existing, link, true);
                return true;
            },
            static (_, _) => false);
        PackageCompactResult result = compactor.Compact(new[] { first, second });

        Assert.Equal(0, result.Linked);
        Assert.Contains(result.Errors, error => error.Contains("no longer matches", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(altered, File.ReadAllBytes(duplicate));
    }

    [Fact]
    public void ScriptScanFindsEnabledAndDisabledAsiFilesOnly()
    {
        string target = Target();
        Directory.CreateDirectory(Path.Combine(target, "scripts"));
        File.WriteAllText(Path.Combine(target, "scripts", "a.asi"), "a");
        File.WriteAllText(Path.Combine(target, "scripts", "b.asi.disabled"), "b");
        File.WriteAllText(Path.Combine(target, "readme.txt"), "readme");
        File.WriteAllText(Path.Combine(target, "loader.dll"), "not managed here");

        ScriptScanResult result = ScriptFiles.Scan(target);

        Assert.True(result.Path.Length > 0);
        Assert.Equal(2, result.Files.Count);
        Assert.Equal(new[] { "scripts/a.asi", "scripts/b.asi.disabled" },
            result.Files.Select(file => file.RelativePath));
        Assert.True(result.Files[0].Enabled);
        Assert.False(result.Files[1].Enabled);
        Assert.Contains("1 enabled", result.Message, StringComparison.Ordinal);

        ScriptFiles.SetEnabled(target, "scripts/b.asi.disabled", true);
        Assert.False(File.Exists(Path.Combine(target, "scripts", "b.asi.disabled")));
        Assert.True(File.Exists(Path.Combine(target, "scripts", "b.asi")));
        Assert.Equal(2, ScriptFiles.Scan(target).Files.Count(file => file.Enabled));

        ScriptFiles.SetEnabled(target, "scripts/a.asi", false);
        Assert.True(File.Exists(Path.Combine(target, "scripts", "a.asi.disabled")));
        Assert.False(File.Exists(Path.Combine(target, "scripts", "a.asi")));
    }

    [Fact]
    public void ScriptToggleRejectsUnsafePathsAndExistingDestinations()
    {
        string target = Target();
        File.WriteAllText(Path.Combine(target, "a.asi"), "a");
        File.WriteAllText(Path.Combine(target, "a.asi.disabled"), "old");

        Assert.Throws<PackageException>(() => ScriptFiles.SetEnabled(target, "a.asi", false));
        Assert.Throws<PackageException>(() => ScriptFiles.SetEnabled(target, "../escape.asi", true));
        Assert.Throws<PackageException>(() => ScriptFiles.SetEnabled(target, "notes.txt", true));
        Assert.Equal("a", File.ReadAllText(Path.Combine(target, "a.asi")));
        Assert.Equal("old", File.ReadAllText(Path.Combine(target, "a.asi.disabled")));

        Assert.Empty(ScriptFiles.Scan(Path.Combine(target, "missing")).Files);
    }

    private string Target()
    {
        string target = Path.Combine(_root, "target-" + Guid.NewGuid().ToString("N")[..6]);
        Directory.CreateDirectory(target);
        return target;
    }

    private ModManager NewManager()
    {
        string data = Path.Combine(_root, "data-" + Guid.NewGuid().ToString("N")[..6]);
        Directory.CreateDirectory(data);
        return new ModManager(
            new JsonStore<ModDatabase>(Path.Combine(data, "mods.json")),
            new JsonStore<HistoryDatabase>(Path.Combine(data, "history.json")),
            Path.Combine(_root, "mods-" + Guid.NewGuid().ToString("N")[..6]),
            Path.Combine(_root, "backups-" + Guid.NewGuid().ToString("N")[..6]));
    }

    private string Package(string stem, string manifest, params (string Name, string Body)[] files)
    {
        string path = Path.Combine(_root, stem + ".zip");
        using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
        using (var writer = new StreamWriter(archive.CreateEntry(Packages.ManifestFileName).Open()))
        {
            writer.Write(manifest);
        }

        foreach (var (name, body) in files)
        {
            using var writer = new StreamWriter(archive.CreateEntry(name).Open());
            writer.Write(body);
        }

        return path;
    }
}
