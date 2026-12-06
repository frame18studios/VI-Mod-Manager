using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using ViModManager.Core;
using ViModManager.Models;
using Xunit;

namespace ViModManager.Tests;

public sealed class ModUpdateTests : IDisposable
{
    private readonly string _root;

    public ModUpdateTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "vimm-update-" + Guid.NewGuid().ToString("N"));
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
            // best-effort
        }
    }

    private ModManager Manager()
    {
        string data = Path.Combine(_root, "data");
        Directory.CreateDirectory(data);
        return new ModManager(
            new JsonStore<ModDatabase>(Path.Combine(data, "mods.json")),
            new JsonStore<HistoryDatabase>(Path.Combine(data, "history.json")),
            Path.Combine(_root, "mods"),
            Path.Combine(_root, "backups"));
    }

    private string Package(string stem, string version, string body)
    {
        string path = Path.Combine(_root, stem + "-" + Guid.NewGuid().ToString("N") + ".zip");
        using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
        using (var writer = new StreamWriter(archive.CreateEntry(Packages.ManifestFileName).Open(), new UTF8Encoding(false)))
        {
            writer.Write($$"""
                {"id":"upd","name":"Upd","version":"{{version}}","files":[{"source":"a.txt","destination":"a.txt"}]}
                """);
        }

        using (var writer = new StreamWriter(archive.CreateEntry("a.txt").Open(), new UTF8Encoding(false)))
        {
            writer.Write(body);
        }

        return path;
    }

    private static LinkUpdate Check(ModRecord mod, LinkUpdateStatus status) =>
        new(mod.Id, mod.Name, "https://example.invalid/pkg", status, "test");

    [Fact]
    public async Task UpdateDownloadsAndReplacesWhenTheCheckAllowsIt()
    {
        ModManager manager = Manager();
        var (mod, _) = manager.ImportPackage(Package("old", "1", "old"));
        mod.SourceUrl = "https://example.invalid/pkg";
        var service = new ModUpdateService(manager);
        bool downloaded = false;

        ModUpdateResult result = await service.UpdateAsync(
            mod,
            targetDir: null,
            check: (m, _) => Task.FromResult(Check(m, LinkUpdateStatus.PossibleUpdate)),
            download: (url, directory, cancellationToken) =>
            {
                downloaded = true;
                string path = Package("new", "2", "new");
                return Task.FromResult(new FetchedPackage(
                    path,
                    Path.GetFileName(path),
                    new FileInfo(path).Length,
                    Hashing.Sha256File(path),
                    new PackageContents(),
                    new Uri("https://example.invalid/pkg")));
            });

        Assert.True(downloaded);
        Assert.NotNull(result.Updated);
        Assert.Contains("Updated", result.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Single(manager.ListMods());
        Assert.NotEqual(mod.Id, manager.ListMods()[0].Id);
    }

    [Fact]
    public async Task CurrentOrUnavailableCheckDownloadsNothing()
    {
        ModManager manager = Manager();
        var (mod, _) = manager.ImportPackage(Package("old", "1", "old"));
        mod.SourceUrl = "https://example.invalid/pkg";
        var service = new ModUpdateService(manager);

        foreach (LinkUpdateStatus status in new[] { LinkUpdateStatus.Current, LinkUpdateStatus.Unavailable })
        {
            ModUpdateResult result = await service.UpdateAsync(
                mod,
                targetDir: null,
                check: (m, _) => Task.FromResult(Check(m, status)),
                download: (_, _, _) => throw new InvalidOperationException("must not download"));

            Assert.Null(result.Updated);
        }
    }

    [Fact]
    public async Task UpdateWithoutASourceLinkIsRefused()
    {
        ModManager manager = Manager();
        var (mod, _) = manager.ImportPackage(Package("old", "1", "old"));
        mod.SourceUrl = "";

        await Assert.ThrowsAsync<PackageException>(() =>
            new ModUpdateService(manager).UpdateAsync(mod, null));
    }
}
