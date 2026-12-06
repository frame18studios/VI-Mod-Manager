using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using ViModManager.Core;
using ViModManager.Models;
using Xunit;

namespace ViModManager.Tests;

/// <summary>Offline coverage for v0.4 link handoff, asset-free modpacks and read-only link checks.</summary>
public sealed class EcosystemIntegrationTests : IDisposable
{
    private readonly string _root;

    public EcosystemIntegrationTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "vimm-eco-" + Guid.NewGuid().ToString("N"));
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
            // Best-effort temp cleanup.
        }
    }

    [Theory]
    [InlineData("vmm://install?url=https%3A%2F%2Fexample.com%2Ffiles%2Fmod.zip", true, "https://example.com/files/mod.zip")]
    [InlineData("vmm://install?url=https://example.com/files/mod.zip", true, "https://example.com/files/mod.zip")]
    [InlineData("vmm://install?url=http://example.com/mod.zip", false, null)]
    [InlineData("vmm://install?url=https://user:pass@example.com/mod.zip", false, null)]
    [InlineData("vmm://open?url=https://example.com/mod.zip", false, null)]
    [InlineData("https://example.com/mod.zip", false, null)]
    [InlineData("not a uri", false, null)]
    public void InstallLinksAreParsedAndValidated(string raw, bool expected, string? url)
    {
        bool result = UriProtocol.TryParseInstall(new[] { raw }, out string? parsed);
        Assert.Equal(expected, result);
        Assert.Equal(url, parsed);
    }

    [Fact]
    public void ProtocolRequestsAreQueuedAndConsumedOnce()
    {
        const string link = "https://example.com/files/queued.zip";

        Assert.False(UriProtocol.HasPendingRequest(_root));
        UriProtocol.QueueRequest(link, _root);
        Assert.True(UriProtocol.HasPendingRequest(_root));

        string[] pending = UriProtocol.TakePending(_root).ToArray();
        Assert.Equal(new[] { link }, pending);
        Assert.Empty(UriProtocol.TakePending(_root));
        Assert.False(UriProtocol.HasPendingRequest(_root));
    }

    [Fact]
    public void InvalidQueuedRequestsAreDiscarded()
    {
        string directory = UriProtocol.RequestDirectory(_root);
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "vimm-link-bad.txt"), "http://example.com/mod.zip");
        File.WriteAllText(Path.Combine(directory, "other.txt"), "https://example.com/mod.zip");

        Assert.Empty(UriProtocol.TakePending(_root));
        Assert.Empty(Directory.GetFiles(directory, "vimm-link-*.txt"));
        Assert.Single(Directory.GetFiles(directory, "other.txt"));
    }

    [Fact]
    public void ModpackRoundTripKeepsOrderSettingsAndVerifiedLinks()
    {
        var first = new ModRecord
        {
            Id = "mod-one",
            Name = "First mod",
            Version = "2",
            Author = "Maker",
            Package = "first.zip",
            Sha256 = "abc123",
            Enabled = true,
            Priority = 4,
            Kind = "Textures",
            FileCount = 3,
            SourceUrl = "https://example.com/files/first.zip",
            SourceETag = "\"v2\"",
            SourceLastModified = "Wed, 30 Sep 2026 12:00:00 GMT",
            SourceLength = 4096,
            Config = new Dictionary<string, string> { ["quality"] = "high" },
        };
        var second = new ModRecord
        {
            Id = "mod-two",
            Name = "Second mod",
            Package = "second.zip",
            Enabled = true,
            Priority = 9,
            SourceUrl = "https://example.com/files/second.zip",
        };
        var profile = new ModProfile
        {
            Name = "Current setup",
            Enabled = new Dictionary<string, bool> { ["mod-one"] = false, ["mod-two"] = true },
            Config = new Dictionary<string, Dictionary<string, string>>
            {
                ["mod-one"] = new() { ["quality"] = "low" },
            },
        };

        ModpackDocument document = ModpackBundles.Build("Shared", new[] { first, second }, profile);
        string path = Path.Combine(_root, "shared.vmmpack");
        ModpackBundles.Write(path, document);

        ModpackDocument loaded = ModpackBundles.Read(path);
        Assert.Equal(ModpackBundles.CurrentVersion, loaded.Version);
        Assert.Equal("Shared", loaded.Name);
        Assert.Equal("Current setup", loaded.ProfileName);
        Assert.False(loaded.ContainsPackageFiles);
        Assert.Equal(2, loaded.Entries.Count);
        Assert.Equal("mod-one", loaded.Entries[0].Id);
        Assert.False(loaded.Entries[0].Enabled);
        Assert.Equal("low", loaded.Entries[0].Config["quality"]);
        Assert.Equal("https://example.com/files/first.zip", loaded.Entries[0].SourceUrl);
        Assert.Equal("\"v2\"", loaded.Entries[0].SourceETag);
        Assert.Equal(4096, loaded.Entries[0].SourceLength);
        Assert.Equal("mod-two", loaded.Entries[1].Id);
        Assert.True(loaded.Entries[1].Enabled);
    }

    [Fact]
    public void ModpackReaderRejectsAssetsForeignVersionsAndUnsafeLinks()
    {
        Assert.Throws<PackageException>(() => ModpackBundles.Read(Path.Combine(_root, "pack.zip")));

        string oversized = Path.Combine(_root, "huge.vmmpack");
        File.WriteAllText(oversized, new string('x', 2 * 1024 * 1024 + 1));
        Assert.Throws<PackageException>(() => ModpackBundles.Read(oversized));

        string assets = Path.Combine(_root, "assets.vmmpack");
        File.WriteAllText(assets, "{\"version\":1,\"containsPackageFiles\":true,\"entries\":[]}");
        Assert.Throws<PackageException>(() => ModpackBundles.Read(assets));

        string future = Path.Combine(_root, "future.vmmpack");
        File.WriteAllText(future, "{\"version\":99,\"entries\":[]}");
        Assert.Throws<PackageException>(() => ModpackBundles.Read(future));

        string unsafeLink = Path.Combine(_root, "unsafe.vmmpack");
        File.WriteAllText(unsafeLink,
            "{\"version\":1,\"entries\":[{\"name\":\"Bad\",\"sourceUrl\":\"http://example.com/a.zip\"}]}");
        ModpackDocument loaded = ModpackBundles.Read(unsafeLink);
        Assert.Equal("", loaded.Entries[0].SourceUrl);
        Assert.Contains(loaded.Warnings, warning => warning.Contains("unsafe", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void UpdateChecksCompareOnlySavedValidators()
    {
        var baseline = new ModRecord
        {
            Id = "one",
            Name = "First",
            SourceUrl = "https://example.com/a.zip",
            SourceETag = "\"v1\"",
            SourceLastModified = "Wed, 30 Sep 2026 12:00:00 GMT",
            SourceLength = 100,
        };

        Assert.Equal(LinkUpdateStatus.PossibleUpdate, LinkUpdateChecker.Compare(
            baseline, new LinkHeaders(new Uri(baseline.SourceUrl), "\"v2\"", baseline.SourceLastModified, 100)).Status);
        Assert.Equal(LinkUpdateStatus.PossibleUpdate, LinkUpdateChecker.Compare(
            baseline, new LinkHeaders(new Uri(baseline.SourceUrl), "\"v1\"", "Thu, 01 Oct 2026 12:00:00 GMT", 100)).Status);
        Assert.Equal(LinkUpdateStatus.PossibleUpdate, LinkUpdateChecker.Compare(
            baseline, new LinkHeaders(new Uri(baseline.SourceUrl), "\"v1\"", baseline.SourceLastModified, 200)).Status);
        Assert.Equal(LinkUpdateStatus.Current, LinkUpdateChecker.Compare(
            baseline, new LinkHeaders(new Uri(baseline.SourceUrl), "\"v1\"", baseline.SourceLastModified, 100)).Status);

        baseline.SourceETag = "";
        baseline.SourceLastModified = "";
        baseline.SourceLength = null;
        Assert.Equal(LinkUpdateStatus.Unknown, LinkUpdateChecker.Compare(
            baseline, new LinkHeaders(new Uri(baseline.SourceUrl), "\"v2\"", null, 200)).Status);
    }

    [Fact]
    public async Task HeaderCheckReadsOnlyHeadersAndRefusesNonHttpsRedirects()
    {
        var methods = new List<HttpMethod>();
        using (var client = new HttpClient(new StubHandler(request =>
        {
            methods.Add(request.Method);
            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(Array.Empty<byte>()),
            };
            response.Headers.ETag = new EntityTagHeaderValue("\"v7\"");
            response.Content.Headers.LastModified = new DateTimeOffset(2026, 10, 1, 0, 0, 0, TimeSpan.Zero);
            response.Content.Headers.ContentLength = 77;
            return response;
        })))
        {
            LinkHeaders headers = await PackageFetcher.CheckHeadersAsync(
                "https://example.com/files/mod.zip", client);
            Assert.Equal(new[] { HttpMethod.Head }, methods);
            Assert.Equal("\"v7\"", headers.ETag);
            Assert.Equal(77, headers.Length);
        }

        using (var client = new HttpClient(new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.Found)
        {
            Headers = { Location = new Uri("http://example.com/files/mod.zip") },
        })))
        {
            await Assert.ThrowsAsync<PackageException>(() => PackageFetcher.CheckHeadersAsync(
                "https://example.com/start", client));
        }

        bool usedGet = false;
        using (var client = new HttpClient(new StubHandler(request =>
        {
            if (request.Method == HttpMethod.Head)
            {
                return new HttpResponseMessage(HttpStatusCode.MethodNotAllowed);
            }

            usedGet = true;
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(Array.Empty<byte>()),
            };
        })))
        {
            LinkHeaders headers = await PackageFetcher.CheckHeadersAsync(
                "https://example.com/files/mod.zip", client);
            Assert.True(usedGet);
            Assert.NotNull(headers.FinalUri);
        }
    }

    [Fact]
    public async Task UpdateCheckSkipsModsWithoutSavedLinks()
    {
        const string page = "<html><a href='https://download.example.com/mod.zip'>Download</a></html>";
        var requests = new List<Uri>();
        using var client = new HttpClient(new StubHandler(request =>
        {
            requests.Add(request.RequestUri!);
            if (request.Method == HttpMethod.Get)
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(page, Encoding.UTF8, "text/html"),
                    RequestMessage = request,
                };
            }

            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(Array.Empty<byte>()),
            };
            response.Headers.ETag = new EntityTagHeaderValue("\"v3\"");
            return response;
        }));

        var mods = new[]
        {
            new ModRecord
            {
                Id = "linked",
                Name = "Linked",
                SourceUrl = "https://example.com/page",
                SourceETag = "\"v1\"",
            },
            new ModRecord { Id = "local", Name = "Local" },
        };

        IReadOnlyList<LinkUpdate> results = await LinkUpdateChecker.CheckAsync(
            mods, client, CancellationToken.None, TimeSpan.Zero);

        Assert.Single(results);
        Assert.Equal("linked", results[0].ModId);
        Assert.Equal(LinkUpdateStatus.PossibleUpdate, results[0].Status);
        Assert.All(requests, uri => Assert.Equal("https", uri.Scheme));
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
