using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using ViModManager.Core;
using ViModManager.Models;

namespace ViModManager.Tests;

public sealed class StudioTests : IDisposable
{
    private readonly string _root;

    public StudioTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "vimm-studio-" + Guid.NewGuid().ToString("N"));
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
            // Best effort cleanup for a temp directory.
        }
    }

    // ---------------------------------------------------------------- builder

    [Fact]
    public void BuildProducesAnImportableManifestPackage()
    {
        string texture = Write("texture.png", "not really a png");
        string notes = Write("notes.txt", "hello");
        ModBuildResult result = ModBuilder.Build(
            new ModBuildRequest
            {
                Name = "My First Mod",
                Version = "1.2.0",
                Author = "Tester",
                Description = "Built in the studio.",
                ConfigDestination = "mods/my-first-mod/settings.json",
                Files = new[]
                {
                    new ModBuildFile(texture, "mods/my-first-mod/texture.png"),
                    new ModBuildFile(notes, "mods/my-first-mod/docs/notes.txt"),
                },
            },
            Path.Combine(_root, "out"));

        Assert.True(File.Exists(result.PackagePath));
        Assert.Equal("my-first-mod", result.Id);
        Assert.Equal(2, result.FileCount);

        PackageContents contents = Packages.Inspect(result.PackagePath);
        Assert.NotNull(contents.Manifest);
        JsonObject manifest = contents.Manifest!;
        Assert.Equal("My First Mod", manifest["name"]!.GetValue<string>());
        Assert.Equal("Texture", manifest["kind"]!.GetValue<string>());
        Assert.Equal("mods/my-first-mod/settings.json", ModConfig.ConfigDestination(manifest));

        var files = Packages.Files(manifest);
        Assert.Equal(2, files.Count);
        Assert.Contains(files, file => file.Destination == "mods/my-first-mod/texture.png");
        Assert.All(files, file => Assert.StartsWith("payload/", file.Source));

        var manager = NewManager();
        var (record, info) = manager.ImportPackage(result.PackagePath);
        Assert.True(record.HasManifest);
        Assert.Equal(3, record.FileCount); // two payload files plus the generated config target
        Assert.Equal(2, Packages.Files(info.Manifest!).Count);
    }

    [Fact]
    public void BuildRejectsUnsafeDestinations()
    {
        string source = Write("texture.png", "data");
        var exception = Assert.Throws<PackageException>(() => ModBuilder.Build(
            new ModBuildRequest
            {
                Name = "Escape",
                Files = new[] { new ModBuildFile(source, "../outside.png") },
            },
            Path.Combine(_root, "out")));
        Assert.Contains("path", exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void BuildRejectsDuplicateDestinations()
    {
        string first = Write("a.png", "a");
        string second = Write("b.png", "b");
        Assert.Throws<PackageException>(() => ModBuilder.Build(
            new ModBuildRequest
            {
                Name = "Duplicates",
                Files = new[]
                {
                    new ModBuildFile(first, "mods/x/file.png"),
                    new ModBuildFile(second, "mods/x/FILE.png"),
                },
            },
            Path.Combine(_root, "out")));
    }

    [Fact]
    public void BuildRejectsMissingSourcesAndEmptyRequests()
    {
        Assert.Throws<PackageException>(() => ModBuilder.Build(
            new ModBuildRequest { Name = "Empty" },
            Path.Combine(_root, "out")));
        Assert.Throws<PackageException>(() => ModBuilder.Build(
            new ModBuildRequest
            {
                Name = "Missing",
                Files = new[] { new ModBuildFile(Path.Combine(_root, "nope.png"), "mods/x/nope.png") },
            },
            Path.Combine(_root, "out")));
        Assert.Throws<PackageException>(() => ModBuilder.Build(
            new ModBuildRequest
            {
                Name = "  ",
                Files = new[] { new ModBuildFile(Write("c.png", "c"), "mods/x/c.png") },
            },
            Path.Combine(_root, "out")));
    }

    [Fact]
    public void BuildDoesNotOverwriteAnExistingPackage()
    {
        string source = Write("asset.obj", "mesh");
        var request = new ModBuildRequest
        {
            Name = "Repeat",
            Files = new[] { new ModBuildFile(source, "mods/repeat/asset.obj") },
        };
        string output = Path.Combine(_root, "out");
        ModBuildResult first = ModBuilder.Build(request, output);
        ModBuildResult second = ModBuilder.Build(request, output);
        Assert.NotEqual(first.PackagePath, second.PackagePath);
        Assert.True(File.Exists(first.PackagePath));
        Assert.True(File.Exists(second.PackagePath));
    }

    // ---------------------------------------------------------------- fetcher

    [Theory]
    [InlineData("http://example.com/mod.zip")]
    [InlineData("file:///C:/mods/mod.zip")]
    [InlineData("ftp://example.com/mod.zip")]
    [InlineData("https://user:pass@example.com/mod.zip")]
    [InlineData("")]
    public void ValidateUrlRejectsUnsafeLinks(string url) =>
        Assert.Throws<PackageException>(() => PackageFetcher.ValidateUrl(url));

    [Fact]
    public async Task DownloadStoresAndInspectsAZipPackage()
    {
        byte[] payload = ZipBytes();
        using var client = new HttpClient(new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(payload),
        }));

        string directory = Path.Combine(_root, "downloads");
        FetchedPackage result = await PackageFetcher
            .DownloadAsync("https://example.com/files/cool-mod.zip", directory, null, default, client);

        Assert.True(File.Exists(result.Path));
        Assert.Equal("cool-mod.zip", result.SuggestedName);
        Assert.Equal(payload.Length, result.Bytes);
        Assert.Equal(64, result.Sha256.Length);
        Assert.Equal(Convert.ToHexString(SHA256.HashData(payload)), result.Sha256);
        Assert.NotNull(result.Contents.Manifest);
        Assert.Equal("Remote Demo", result.Contents.Manifest!["name"]!.GetValue<string>());
    }

    [Fact]
    public async Task DownloadUsesTheServerFileName()
    {
        byte[] payload = ZipBytes();
        using var client = new HttpClient(new StubHandler(_ =>
        {
            var content = new ByteArrayContent(payload);
            content.Headers.ContentDisposition = new ContentDispositionHeaderValue("attachment")
            {
                FileName = "\"night textures.zip\"",
            };
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
        }));

        FetchedPackage result = await PackageFetcher
            .DownloadAsync("https://example.com/download/9", Path.Combine(_root, "downloads"), null, default, client);
        Assert.Equal("night textures.zip", result.SuggestedName);
    }

    [Fact]
    public async Task DownloadRejectsHtmlPagesAndCleansUp()
    {
        using var client = new HttpClient(new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("<!doctype html><html>login</html>", Encoding.UTF8, "text/html"),
        }));

        string directory = Path.Combine(_root, "downloads");
        var exception = await Assert.ThrowsAsync<PackageException>(() =>
            PackageFetcher.DownloadAsync("https://example.com/mod-page", directory, null, default, client));
        Assert.Contains("web page", exception.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(Directory.Exists(directory) ? Directory.GetFiles(directory) : Array.Empty<string>());
    }

    [Fact]
    public async Task DownloadRejectsInsecureRedirects()
    {
        using var client = new HttpClient(new StubHandler(_ =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.Redirect);
            response.Headers.Location = new Uri("http://example.com/mod.zip");
            return response;
        }));

        var exception = await Assert.ThrowsAsync<PackageException>(() =>
            PackageFetcher.DownloadAsync(
                "https://example.com/mod.zip",
                Path.Combine(_root, "downloads"),
                null,
                default,
                client));
        Assert.Contains("HTTPS", exception.Message);
    }

    [Fact]
    public async Task DownloadStopsAfterTooManyRedirects()
    {
        using var client = new HttpClient(new StubHandler(request =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.Found);
            response.Headers.Location = new Uri("https://example.com/again");
            return response;
        }));

        var exception = await Assert.ThrowsAsync<PackageException>(() =>
            PackageFetcher.DownloadAsync(
                "https://example.com/mod.zip",
                Path.Combine(_root, "downloads"),
                null,
                default,
                client));
        Assert.Contains("redirect", exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task DownloadEnforcesTheSizeLimit()
    {
        using var client = new HttpClient(new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(new byte[4096]),
        }));

        await Assert.ThrowsAsync<PackageException>(() =>
            PackageFetcher.DownloadAsync(
                "https://example.com/big.zip",
                Path.Combine(_root, "downloads"),
                null,
                default,
                client,
                maxBytes: 1024));
    }

    [Fact]
    public async Task DownloadReportsHttpErrors()
    {
        using var client = new HttpClient(new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.NotFound)));
        var exception = await Assert.ThrowsAsync<PackageException>(() =>
            PackageFetcher.DownloadAsync(
                "https://example.com/gone.zip",
                Path.Combine(_root, "downloads"),
                null,
                default,
                client));
        Assert.Contains("404", exception.Message);
    }

    [Fact]
    public void FormatBytesIsReadable()
    {
        Assert.Equal("512 B", PackageFetcher.FormatBytes(512));
        Assert.Equal("1 KB", PackageFetcher.FormatBytes(1024));
        Assert.Equal("1.5 MB", PackageFetcher.FormatBytes(1024 * 1024 + 512 * 1024));
    }

    // ---------------------------------------------------------------- helpers

    private ModManager NewManager()
    {
        string data = Path.Combine(_root, "data");
        Directory.CreateDirectory(data);
        return new ModManager(
            new JsonStore<ModDatabase>(Path.Combine(data, "mods.json")),
            new JsonStore<HistoryDatabase>(Path.Combine(data, "history.json")),
            Path.Combine(_root, "mods"),
            Path.Combine(_root, "backups"));
    }

    private string Write(string name, string body)
    {
        string path = Path.Combine(_root, name);
        File.WriteAllText(path, body);
        return path;
    }

    private static byte[] ZipBytes()
    {
        using var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, true))
        {
            using (var writer = new StreamWriter(archive.CreateEntry(Packages.ManifestFileName).Open()))
            {
                writer.Write("{\"name\":\"Remote Demo\",\"version\":\"2.0.0\"}");
            }

            using (var writer = new StreamWriter(archive.CreateEntry("payload/demo.txt").Open()))
            {
                writer.Write("remote payload");
            }
        }

        return stream.ToArray();
    }

    [Fact]
    public async Task ResolvesArchiveLinkFromAModPage()
    {
        const string page =
            "<html><body><a href='/login'>Log in</a>"
            + "<a href='/downloads/sample-graphics.zip'>Download Sample Graphics</a></body></html>";

        using var client = new HttpClient(new StubHandler(request => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(page, Encoding.UTF8, "text/html"),
            RequestMessage = request,
        }));

        PageProbe probe = await PackageFetcher.ProbeAsync(
            "https://mods.example.test/en/sample-graphics-overhaul/",
            CancellationToken.None,
            client);

        Assert.NotNull(probe.Download);
        Assert.EndsWith("/downloads/sample-graphics.zip", probe.Download!.AbsolutePath, StringComparison.Ordinal);
    }

    [Fact]
    public async Task DirectArchiveLinkIsUsedWithoutReadingThePage()
    {
        bool requested = false;
        using var client = new HttpClient(new StubHandler(_ =>
        {
            requested = true;
            return new HttpResponseMessage(HttpStatusCode.OK);
        }));

        PageProbe probe = await PackageFetcher.ProbeAsync(
            "https://example.com/files/mod.zip", CancellationToken.None, client);

        Assert.False(requested);
        Assert.Equal("https://example.com/files/mod.zip", probe.Download!.ToString());
    }

    [Fact]
    public async Task PageWithoutAnArchiveLinkReportsWhy()
    {
        const string page = "<a href='/login'>Login</a><a href='/premium'>Go premium</a>";
        using var client = new HttpClient(new StubHandler(request => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(page, Encoding.UTF8, "text/html"),
            RequestMessage = request,
        }));

        PageProbe probe = await PackageFetcher.ProbeAsync(
            "https://example.com/mod/thing/", CancellationToken.None, client);

        Assert.Null(probe.Download);
        Assert.False(string.IsNullOrWhiteSpace(probe.Note));
    }

    [Fact]
    public async Task ScriptedDownloadButtonIsExplained()
    {
        const string page =
            "<div data-community-download-public=\"1\" class=\"community-download-button\"></div>";

        using var client = new HttpClient(new StubHandler(request => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(page, Encoding.UTF8, "text/html"),
            RequestMessage = request,
        }));

        PageProbe probe = await PackageFetcher.ProbeAsync(
            "https://mods.example.test/en/sample-graphics-overhaul/", CancellationToken.None, client);

        Assert.Null(probe.Download);
        Assert.Contains("browser", probe.Note!);
    }

    [Fact]
    public async Task CaptchaGatedDownloadPageReportsTheRealReason()
    {
        const string page =
            "<script src=\"https://challenges.cloudflare.com/turnstile/v0/api.js?render=explicit\"></script>"
            + "<div id=\"community-download-captcha\"></div>"
            + "<a href=\"?download=1\">click here</a>";

        using var client = new HttpClient(new StubHandler(request => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(page, Encoding.UTF8, "text/html"),
            RequestMessage = request,
        }));

        PageProbe probe = await PackageFetcher.ProbeAsync(
            "https://mods.example.test/en/sample-mod/download/1/", CancellationToken.None, client);

        Assert.Null(probe.Download);
        Assert.Contains("CAPTCHA", probe.Note!);
    }

    [Fact]
    public async Task CaptchaPageThatStillLinksAnArchiveIsFollowed()
    {
        const string page =
            "<script src=\"https://challenges.cloudflare.com/turnstile/v0/api.js\"></script>"
            + "<a href='/files/sample-assets.zip'>Download</a>";

        using var client = new HttpClient(new StubHandler(request => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(page, Encoding.UTF8, "text/html"),
            RequestMessage = request,
        }));

        PageProbe probe = await PackageFetcher.ProbeAsync(
            "https://example.com/mod/sample-assets/", CancellationToken.None, client);

        Assert.EndsWith("/files/sample-assets.zip", probe.Download!.AbsolutePath, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RefusedTicketDownloadExplainsWhy()
    {
        using var client = new HttpClient(new StubHandler(request => new HttpResponseMessage(HttpStatusCode.Forbidden)
        {
            Content = new StringContent(string.Empty, Encoding.UTF8, "text/html"),
            RequestMessage = request,
        }));

        PackageException error = await Assert.ThrowsAsync<PackageException>(() => PackageFetcher.DownloadAsync(
            "https://mods.example.test/en/sample-mod/download/1/?download=1",
            Path.Combine(_root, "captcha"), null, default, client));

        Assert.Contains("403", error.Message);
        Assert.Contains("CAPTCHA", error.Message);
    }

    [Fact]
    public async Task ResolvesNonZipArchiveLinksOnAPage()
    {
        const string page = "<a href='/login'>Log in</a><a href='/files/sample-assets.rar'>Download Sample Assets</a>";
        using var client = new HttpClient(new StubHandler(request => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(page, Encoding.UTF8, "text/html"),
            RequestMessage = request,
        }));

        PageProbe probe = await PackageFetcher.ProbeAsync(
            "https://example.com/mod/sample-assets/", CancellationToken.None, client);

        Assert.NotNull(probe.Download);
        Assert.EndsWith(".rar", probe.Download!.AbsolutePath, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>A real 7z built by bsdtar: packs/head_mr1_lat_006_m_full.ydr plus an empty scripts.lua.</summary>
    private const string SevenZipFixture =
        "N3q8ryccAAOd/zexugAAAAAAAAAiAAAAAAAAAEm5qawANpvIsFcX2WTEF28jiRcf//+jTgAAAACBMweuD89dLwwHyEOAg4Fb/6x2z3g/DmocAXHgn0w0BuvS9o075xo917OYVzmg7YK/Ya9DE1Y2YLR92hP0GLQ1QCpz32jbOVpTAmsIgsGbluGMxrHucAkW7V+UR+sunGZxuaKGIBTy6TaZDuopOrKcDQpMqY60T52uhrvvv3QaZh9AEE3j27pM6en5jyj2kx+2lXzNkPib8c0XylP//83IQAAXBhYBCYCkAAcLAQABIwMBAQVdAACAAAyA/AoBKTndwgAA";

    [Fact]
    public async Task DownloadsSingleFileModsLikeJsonOrScripts()
    {
        const string json = "{\"fov\": 90}";
        using var client = new HttpClient(new StubHandler(_ =>
        {
            var content = new StringContent(json, Encoding.UTF8, "application/json");
            content.Headers.ContentDisposition = new ContentDispositionHeaderValue("attachment")
            {
                FileName = "\"camera-settings.json\"",
            };
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
        }));

        FetchedPackage result = await PackageFetcher.DownloadAsync(
            "https://example.com/files/camera-settings.json", Path.Combine(_root, "single"), null, default, client);

        Assert.Equal("single file", result.Note);
        Assert.Equal("camera-settings.json", Path.GetFileName(result.Path));
        Assert.Contains("camera-settings.json", result.Contents.Entries);
        Assert.Equal(json, await File.ReadAllTextAsync(result.Path));
    }

    [Fact]
    public async Task DownloadsAndUnpacksSevenZipPayloads()
    {
        byte[] payload = Convert.FromBase64String(SevenZipFixture);
        using var client = new HttpClient(new StubHandler(_ =>
        {
            var content = new ByteArrayContent(payload);
            content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
            content.Headers.ContentDisposition = new ContentDispositionHeaderValue("attachment")
            {
                FileName = "\"sample-graphics.7z\"",
            };
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
        }));

        FetchedPackage result = await PackageFetcher.DownloadAsync(
            "https://example.com/download/7", Path.Combine(_root, "archive-dl"), null, default, client);

        Assert.True(Directory.Exists(result.Path));
        Assert.Contains("packs/head_mr1_lat_006_m_full.ydr", result.Contents.Entries);
        Assert.Contains("7z", result.Note);
        Assert.Equal("sample-graphics.7z", result.SuggestedName);
    }

    [Fact]
    public void DetectsForeignArchiveSignatures()
    {
        string sevenZip = Path.Combine(_root, "a.7z");
        File.WriteAllBytes(sevenZip, new byte[] { 0x37, 0x7A, 0xBC, 0xAF, 0x27, 0x1C, 0x00, 0x04 });
        string rar = Path.Combine(_root, "a.rar");
        File.WriteAllBytes(rar, new byte[] { (byte)'R', (byte)'a', (byte)'r', (byte)'!', 0x1A, 0x07, 0x00 });
        string plain = Path.Combine(_root, "a.txt");
        File.WriteAllText(plain, "hello");

        string zip = Path.Combine(_root, "a.zip");
        using (var stream = new FileStream(zip, FileMode.Create))
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create))
        {
            archive.CreateEntry("x.txt");
        }

        Assert.Equal(ArchiveKind.SevenZip, Archives.Detect(sevenZip));
        Assert.Equal(ArchiveKind.Rar, Archives.Detect(rar));
        Assert.Equal(ArchiveKind.Zip, Archives.Detect(zip));
        Assert.Equal(ArchiveKind.Other, Archives.Detect(plain));
    }

    [Fact]
    public void ExtractionStaysInsideTheDestinationFolder()
    {
        string archivePath = Path.Combine(_root, "hostile.zip");
        using (var stream = new FileStream(archivePath, FileMode.Create))
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create))
        {
            using (var writer = new StreamWriter(archive.CreateEntry("good/file.txt").Open()))
            {
                writer.Write("ok");
            }

            using (var writer = new StreamWriter(archive.CreateEntry("../escaped.txt").Open()))
            {
                writer.Write("bad");
            }
        }

        string destination = Path.Combine(_root, "out");
        Archives.ExtractTo(archivePath, destination);

        Assert.True(File.Exists(Path.Combine(destination, "good", "file.txt")));
        Assert.False(File.Exists(Path.Combine(_root, "escaped.txt")));
    }

    private sealed class StubHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _respond;

        public StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) => _respond = respond;

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) => Task.FromResult(_respond(request));
    }
}
