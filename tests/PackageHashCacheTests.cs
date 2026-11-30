using System;
using System.IO;
using System.IO.Compression;
using System.Text;
using ViModManager.Core;
using ViModManager.Models;
using Xunit;

namespace ViModManager.Tests;

/// <summary>
/// Package hashes are cached by size and last-write time so deploying a large archive does not
/// re-read it on every plan. The cache must answer without touching the file and must re-hash once
/// the fingerprint changes.
/// </summary>
public sealed class PackageHashCacheTests : IDisposable
{
    private readonly string _root;

    public PackageHashCacheTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "vimm-hash-" + Guid.NewGuid().ToString("N"));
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
    public void RepeatedHashCallsReturnTheSameDigest()
    {
        ModManager manager = NewManager();
        var (mod, _) = manager.ImportPackage(Package("cache"));
        string path = Path.Combine(manager.ModsDir, mod.Package);

        string first = manager.Cache.Sha256For(path);
        string second = manager.Cache.Sha256For(path);

        Assert.Equal(first, second);
        Assert.Equal(mod.Sha256, first);
    }

    [Fact]
    public void ChangingTheArchiveInvalidatesTheCachedHash()
    {
        ModManager manager = NewManager();
        var (mod, _) = manager.ImportPackage(Package("changing"));
        string path = Path.Combine(manager.ModsDir, mod.Package);

        string first = manager.Cache.Sha256For(path);

        // Rewrite the package so its size and timestamp both change.
        File.WriteAllText(path, "not the archive that was imported");
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(1));

        string second = manager.Cache.Sha256For(path);
        Assert.NotEqual(first, second);
    }

    private ModManager NewManager()
    {
        string data = Path.Combine(_root, "data-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(data);
        return new ModManager(
            new JsonStore<ModDatabase>(Path.Combine(data, "mods.json")),
            new JsonStore<HistoryDatabase>(Path.Combine(data, "history.json")),
            Path.Combine(_root, "mods"),
            Path.Combine(_root, "backups"));
    }

    private string Package(string stem)
    {
        string path = Path.Combine(_root, stem + ".zip");
        using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
        using (var writer = new StreamWriter(
                   archive.CreateEntry(Packages.ManifestFileName).Open(), new UTF8Encoding(false)))
        {
            writer.Write("""
            {
              "id": "hash-cache",
              "name": "Hash Cache",
              "files": [ { "source": "a.txt", "destination": "a.txt" } ]
            }
            """);
        }

        using (var payload = new StreamWriter(
                   archive.CreateEntry("a.txt").Open(), new UTF8Encoding(false)))
        {
            payload.Write("payload");
        }

        return path;
    }
}
