using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using ViModManager.Core;
using ViModManager.Models;
using Xunit;

namespace ViModManager.Tests;

/// <summary>Fast, offline coverage for the fetcher's ceiling, resume, retry and resolver paths.</summary>
public sealed class DownloadTests : IDisposable
{
    private readonly string _root;

    public DownloadTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "vimm-download-" + Guid.NewGuid().ToString("N"));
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

    [Fact]
    public async Task NormalDownloadUsesTheRaisedCeilingAndLeavesNoPartialState()
    {
        byte[] payload = ZipBytes();
        using var client = new HttpClient(new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(payload),
        }));

        string directory = Path.Combine(_root, "normal");
        FetchedPackage result = await PackageFetcher.DownloadAsync(
            "https://example.com/files/mod.zip", directory, client: client);

        Assert.Equal(64L * 1024 * 1024 * 1024, PackageFetcher.DefaultMaxBytes);
        Assert.Equal(payload.Length, result.Bytes);
        Assert.Equal(Convert.ToHexString(SHA256.HashData(payload)), result.Sha256);
        Assert.EndsWith("mod.zip", result.Path, StringComparison.OrdinalIgnoreCase);
        Assert.Single(Directory.GetFiles(directory));
        Assert.DoesNotContain(Directory.GetFiles(directory), path => path.EndsWith(".part", StringComparison.Ordinal));
    }

    [Fact]
    public async Task InterruptedDownloadResumesWhenTheValidatorAndRangeMatch()
    {
        const string url = "https://example.com/files/resume.zip";
        byte[] payload = ZipBytes();
        const int prefix = 11;
        int calls = 0;
        var ranges = new System.Collections.Generic.List<long?>();

        using var client = new HttpClient(new StubHandler(request =>
        {
            calls++;
            ranges.Add(request.Headers.Range?.Ranges.FirstOrDefault()?.From);
            if (calls == 1)
            {
                var response = new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StreamContent(new FaultingStream(payload, prefix)),
                };
                response.Headers.ETag = new EntityTagHeaderValue("\"v1\"");
                return response;
            }

            Assert.Equal(prefix, request.Headers.Range?.Ranges.Single().From);
            Assert.NotNull(request.Headers.IfRange);
            var remaining = new ByteArrayContent(payload.Skip(prefix).ToArray());
            remaining.Headers.ContentRange = new ContentRangeHeaderValue(prefix, payload.Length - 1, payload.Length);
            var resumed = new HttpResponseMessage(HttpStatusCode.PartialContent) { Content = remaining };
            resumed.Headers.ETag = new EntityTagHeaderValue("\"v1\"");
            return resumed;
        }));

        FetchedPackage result = await PackageFetcher.DownloadAsync(
            url, Path.Combine(_root, "resume"), null, default, client);

        Assert.Equal(2, calls);
        Assert.Equal(new long?[] { null, prefix }, ranges);
        Assert.Equal(payload.Length, result.Bytes);
        Assert.Equal(Convert.ToHexString(SHA256.HashData(payload)), result.Sha256);
        Assert.Single(Directory.GetFiles(Path.GetDirectoryName(result.Path)!));
    }

    [Fact]
    public async Task CancellationDuringWriteCheckpointsOnlyCommittedBytes()
    {
        const string url = "https://example.com/files/cancel.zip";
        byte[] payload = ZipBytes();
        const int committed = 4;
        using var cts = new CancellationTokenSource();
        int calls = 0;

        using var cancelClient = new HttpClient(new StubHandler(_ =>
        {
            calls++;
            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StreamContent(new CancelAfterChunksStream(payload, 4, 2, cts)),
            };
            response.Headers.ETag = new EntityTagHeaderValue("\"v1\"");
            return response;
        }));

        string directory = Path.Combine(_root, "cancel");
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            PackageFetcher.DownloadAsync(url, directory, null, cts.Token, cancelClient));

        Assert.Equal(1, calls);
        string part = Assert.Single(Directory.GetFiles(directory, "*.part"));
        DownloadState? state = System.Text.Json.JsonSerializer.Deserialize<DownloadState>(
            File.ReadAllText(part + ".json"));
        Assert.NotNull(state);
        Assert.Equal(committed, state!.Bytes);
        Assert.True(new FileInfo(part).Length >= committed);

        using var resumeClient = new HttpClient(new StubHandler(request =>
        {
            Assert.Equal(committed, request.Headers.Range?.Ranges.Single().From);
            Assert.NotNull(request.Headers.IfRange);
            var remaining = new ByteArrayContent(payload.Skip(committed).ToArray());
            remaining.Headers.ContentRange = new ContentRangeHeaderValue(
                committed, payload.Length - 1, payload.Length);
            var response = new HttpResponseMessage(HttpStatusCode.PartialContent) { Content = remaining };
            response.Headers.ETag = new EntityTagHeaderValue("\"v1\"");
            return response;
        }));

        FetchedPackage result = await PackageFetcher.DownloadAsync(url, directory, null, default, resumeClient);
        Assert.Equal(payload.Length, result.Bytes);
        Assert.Equal(Convert.ToHexString(SHA256.HashData(payload)), result.Sha256);
    }

    [Fact]
    public async Task ServerThatIgnoresRangeRestartsFromZeroWithTheSameResponse()
    {
        const string url = "https://example.com/files/ignored-range.zip";
        byte[] payload = ZipBytes();
        const int prefix = 7;
        int calls = 0;
        var ranges = new System.Collections.Generic.List<long?>();

        using var client = new HttpClient(new StubHandler(request =>
        {
            calls++;
            ranges.Add(request.Headers.Range?.Ranges.FirstOrDefault()?.From);
            HttpContent content = calls == 1
                ? new StreamContent(new FaultingStream(payload, prefix))
                : new ByteArrayContent(payload);
            var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
            response.Headers.ETag = new EntityTagHeaderValue("\"v1\"");
            return response;
        }));

        FetchedPackage result = await PackageFetcher.DownloadAsync(
            url, Path.Combine(_root, "ignored"), null, default, client);

        Assert.Equal(2, calls);
        Assert.Equal(new long?[] { null, prefix }, ranges);
        Assert.Equal(Convert.ToHexString(SHA256.HashData(payload)), result.Sha256);
        Assert.Equal(payload.Length, result.Bytes);
        Assert.Single(Directory.GetFiles(Path.GetDirectoryName(result.Path)!));
    }

    [Fact]
    public async Task ChangedValidatorRestartsFromZero()
    {
        const string url = "https://example.com/files/changed-validator.zip";
        byte[] payload = ZipBytes();
        const int prefix = 9;
        int calls = 0;
        var ranges = new System.Collections.Generic.List<long?>();

        using var client = new HttpClient(new StubHandler(request =>
        {
            calls++;
            ranges.Add(request.Headers.Range?.Ranges.FirstOrDefault()?.From);
            if (calls == 1)
            {
                var response = new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StreamContent(new FaultingStream(payload, prefix)),
                };
                response.Headers.ETag = new EntityTagHeaderValue("\"v1\"");
                return response;
            }

            if (calls == 2)
            {
                Assert.Equal(prefix, request.Headers.Range?.Ranges.Single().From);
                var remaining = new ByteArrayContent(payload.Skip(prefix).ToArray());
                remaining.Headers.ContentRange = new ContentRangeHeaderValue(prefix, payload.Length - 1, payload.Length);
                var changed = new HttpResponseMessage(HttpStatusCode.PartialContent) { Content = remaining };
                changed.Headers.ETag = new EntityTagHeaderValue("\"v2\"");
                return changed;
            }

            Assert.Null(request.Headers.Range);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(payload) };
        }));

        FetchedPackage result = await PackageFetcher.DownloadAsync(
            url, Path.Combine(_root, "validator"), null, default, client);

        Assert.Equal(3, calls);
        Assert.Equal(new long?[] { null, prefix, null }, ranges);
        Assert.Equal(Convert.ToHexString(SHA256.HashData(payload)), result.Sha256);
        Assert.Equal(payload.Length, result.Bytes);
    }

    [Fact]
    public async Task TransientStatusResponsesAreRetriedThenSucceed()
    {
        byte[] payload = ZipBytes();
        int calls = 0;
        using var client = new HttpClient(new StubHandler(_ =>
        {
            calls++;
            if (calls == 1)
            {
                var tooMany = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
                tooMany.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.Zero);
                return tooMany;
            }

            if (calls == 2)
            {
                return new HttpResponseMessage(HttpStatusCode.InternalServerError);
            }

            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(payload) };
        }));

        FetchedPackage result = await PackageFetcher.DownloadAsync(
            "https://example.com/files/retry.zip", Path.Combine(_root, "retry"), null, default, client);

        Assert.Equal(3, calls);
        Assert.Equal(Convert.ToHexString(SHA256.HashData(payload)), result.Sha256);
        Assert.Single(Directory.GetFiles(Path.GetDirectoryName(result.Path)!));
    }

    [Fact]
    public async Task LoginAndCaptchaPagesKeepTheirRefusals()
    {
        const string mediaFire = "<html><a id='downloadButton' href='https://download.example.com/mod.zip'>Get</a>"
            + "<div class='g-recaptcha'></div></html>";
        using (var client = new HttpClient(new StubHandler(request => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(mediaFire, Encoding.UTF8, "text/html"),
            RequestMessage = request,
        })))
        {
            PageProbe probe = await PackageFetcher.ProbeAsync(
                "https://www.mediafire.com/file/abc/mod.zip/file", CancellationToken.None, client);
            Assert.Null(probe.Download);
            Assert.Contains("CAPTCHA", probe.Note!, StringComparison.Ordinal);
        }

        const string github = "<html>You must be logged in to download."
            + "<a href='/owner/repo/releases/download/v1/mod.zip'>Download</a></html>";
        using (var client = new HttpClient(new StubHandler(request => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(github, Encoding.UTF8, "text/html"),
            RequestMessage = request,
        })))
        {
            PageProbe probe = await PackageFetcher.ProbeAsync(
                "https://github.com/owner/repo/releases", CancellationToken.None, client);
            Assert.Null(probe.Download);
            Assert.Contains("signing in", probe.Note!, StringComparison.Ordinal);
        }

        using (var client = new HttpClient(new StubHandler(request => new HttpResponseMessage(HttpStatusCode.Forbidden)
        {
            Content = new StringContent("<html>login</html>", Encoding.UTF8, "text/html"),
            RequestMessage = request,
        })))
        {
            PackageException error = await Assert.ThrowsAsync<PackageException>(() =>
                PackageFetcher.DownloadAsync(
                    "https://example.com/download/42", Path.Combine(_root, "refused"), null, default, client));
            Assert.Contains("403", error.Message);
            Assert.Contains("CAPTCHA", error.Message);
            Assert.Empty(Directory.GetFiles(Path.Combine(_root, "refused")));
        }
    }

    [Fact]
    public async Task HostResolversOnlyReadPublishedHttpsAssets()
    {
        const string githubPage = "<html>"
            + "<a href='/owner/repo/archive/refs/tags/v1.zip'>Source code (zip)</a>"
            + "<a href='/owner/repo/releases/download/v1/mod.zip'>Download mod</a></html>";
        using (var client = new HttpClient(new StubHandler(request => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(githubPage, Encoding.UTF8, "text/html"),
            RequestMessage = request,
        })))
        {
            PageProbe probe = await PackageFetcher.ProbeAsync(
                "https://github.com/owner/repo/releases/tag/v1", CancellationToken.None, client);
            Assert.NotNull(probe.Download);
            Assert.EndsWith("/releases/download/v1/mod.zip", probe.Download!.AbsolutePath, StringComparison.Ordinal);
        }

        const string mediaFire = "<html><a id='downloadButton' href='https://download.example.com/abc/mod.zip'>Download</a></html>";
        using (var client = new HttpClient(new StubHandler(request => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(mediaFire, Encoding.UTF8, "text/html"),
            RequestMessage = request,
        })))
        {
            PageProbe probe = await PackageFetcher.ProbeAsync(
                "https://www.mediafire.com/file/abc/mod.zip/file", CancellationToken.None, client);
            Assert.Equal("https://download.example.com/abc/mod.zip", probe.Download!.ToString());
        }

        using (var client = new HttpClient(new StubHandler(request => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("<html>Download <a href='/uc?export=download&confirm=t&id=ABC_123'>file</a></html>",
                Encoding.UTF8, "text/html"),
            RequestMessage = request,
        })))
        {
            PageProbe probe = await PackageFetcher.ProbeAsync(
                "https://drive.google.com/file/d/ABC_123/view", CancellationToken.None, client);
            Assert.Equal(
                "https://drive.google.com/uc?export=download&id=ABC_123&confirm=t",
                probe.Download!.ToString());
        }
    }

    [Fact]
    public async Task GitHubLazyAssetFragmentIsRead()
    {
        // Modern release pages lazy-load assets with <include-fragment src="...">, not an anchor.
        const string tagPage = "<html><include-fragment loading='lazy' "
            + "src='https://github.com/owner/repo/releases/expanded_assets/v1'></include-fragment></html>";
        const string fragment = "<html>"
            + "<a href='/owner/repo/archive/refs/tags/v1.zip'>Source code (zip)</a>"
            + "<a href='/owner/repo/releases/download/v1/mod.zip'>mod.zip</a></html>";

        using var client = new HttpClient(new StubHandler(request => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(
                request.RequestUri!.AbsolutePath.Contains("expanded_assets", StringComparison.Ordinal)
                    ? fragment
                    : tagPage,
                Encoding.UTF8,
                "text/html"),
            RequestMessage = request,
        }));

        PageProbe probe = await PackageFetcher.ProbeAsync(
            "https://github.com/owner/repo/releases/tag/v1", CancellationToken.None, client);

        Assert.NotNull(probe.Download);
        Assert.EndsWith("/releases/download/v1/mod.zip", probe.Download!.AbsolutePath, StringComparison.Ordinal);
    }

    [Fact]
    public async Task GitHubReleaseExposesEveryAssetForChoice()
    {
        const string tagPage = "<html><include-fragment "
            + "src='https://github.com/owner/repo/releases/expanded_assets/v2'></include-fragment></html>";
        const string fragment = "<html>"
            + "<a href='/owner/repo/releases/download/v2/a-larp.zip'>a</a>"
            + "<a href='/owner/repo/releases/download/v2/b-victory.zip'>b</a>"
            + "<a href='/owner/repo/releases/download/v2/SHA256SUMS.txt'>sums</a>"
            + "<a href='/owner/repo/archive/refs/tags/v2.zip'>Source code (zip)</a></html>";

        using var client = new HttpClient(new StubHandler(request => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(
                request.RequestUri!.AbsolutePath.Contains("expanded_assets", StringComparison.Ordinal)
                    ? fragment
                    : tagPage,
                Encoding.UTF8,
                "text/html"),
            RequestMessage = request,
        }));

        PageProbe probe = await PackageFetcher.ProbeAsync(
            "https://github.com/owner/repo/releases/tag/v2", CancellationToken.None, client);

        Assert.EndsWith("/releases/download/v2/a-larp.zip", probe.Download!.AbsolutePath,
            StringComparison.Ordinal);
        Assert.Contains(probe.Candidates, item => item.EndsWith("b-victory.zip", StringComparison.Ordinal));
        Assert.Contains(probe.Candidates, item => item.EndsWith("SHA256SUMS.txt", StringComparison.Ordinal));
        Assert.DoesNotContain(probe.Candidates, item => item.Contains("/archive/", StringComparison.Ordinal));
    }

    [Fact]
    public async Task GitHubReleasesIndexListsVersions()
    {
        const string index = "<html>"
            + "<a href='/owner/repo/releases/tag/v1'>v1</a>"
            + "<a href='/owner/repo/releases/tag/v2'>v2</a></html>";
        using var client = new HttpClient(new StubHandler(request => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(index, Encoding.UTF8, "text/html"),
            RequestMessage = request,
        }));

        PageProbe probe = await PackageFetcher.ProbeAsync(
            "https://github.com/owner/repo/releases/", CancellationToken.None, client);

        Assert.Contains(probe.Candidates, item => item.EndsWith("/releases/tag/v1", StringComparison.Ordinal));
        Assert.Contains(probe.Candidates, item => item.EndsWith("/releases/tag/v2", StringComparison.Ordinal));
    }

    [Fact]
    public void AutoLimitAndSettingsDefaultsAreExplicit()
    {
        var settings = new AppSettings();
        Assert.True(settings.AutoDownloadLimit);
        Assert.Equal(65536, settings.MaxDownloadMb);
        settings.AutoDownloadLimit = false;
        settings.MaxDownloadMb = 256;
        settings.ResetAll();
        Assert.True(settings.AutoDownloadLimit);
        Assert.Equal(65536, settings.MaxDownloadMb);

        long auto = PackageFetcher.AutoLimitBytes(_root);
        Assert.InRange(auto, 64L * 1024 * 1024, 64L * 1024 * 1024 * 1024);
        // Free space can move while other tests write to the same temp drive; allow one
        // granularity step rather than demanding two reads of the gauge agree exactly.
        long fallback = PackageFetcher.AutoLimitBytes(
            Path.Combine(_root, "does-not-exist", "deep"));
        Assert.InRange(Math.Abs(auto - fallback), 0, 64L * 1024 * 1024);
    }

    [Fact]
    public void ParseLinksKeepsValidEntriesAndReportsBadOnes()
    {
        const string valid = "https://example.com/files/mod.zip";
        var (links, errors) = PackageFetcher.ParseLinks(
            valid + "\nhttp://example.com/no-tls\n" + valid + ";https://example.com/page");

        Assert.Equal(new[] { valid, "https://example.com/page" }, links.Select(uri => uri.ToString()));
        Assert.Contains(errors, error => error.Contains("Only https", StringComparison.Ordinal));
        Assert.Contains(errors, error => error.Contains("duplicate", StringComparison.Ordinal));

        string first = PackageFetcher.DownloadFolderFor(valid);
        Assert.Equal(first, PackageFetcher.DownloadFolderFor(valid));
        Assert.NotEqual(first, PackageFetcher.DownloadFolderFor("https://example.com/page"));
    }

    private static byte[] ZipBytes()
    {
        using var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, true))
        {
            using var writer = new StreamWriter(archive.CreateEntry("payload/demo.txt").Open());
            writer.Write("remote payload");
        }

        return stream.ToArray();
    }

    private sealed class StubHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _respond;

        public StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) => _respond = respond;

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) => Task.FromResult(_respond(request));
    }

    /// <summary>
    /// Returns fixed-size chunks and cancels the caller's token after a chosen number of reads.
    /// This makes the next destination write fail after the chunk was read but before it was
    /// committed, which is the exact window where a resume sidecar can become dishonest.
    /// </summary>
    private sealed class CancelAfterChunksStream : Stream
    {
        private readonly byte[] _data;
        private readonly int _chunk;
        private readonly int _readsBeforeCancel;
        private readonly CancellationTokenSource _source;
        private int _offset;
        private int _reads;

        public CancelAfterChunksStream(byte[] data, int chunk, int readsBeforeCancel, CancellationTokenSource source)
        {
            _data = data;
            _chunk = chunk;
            _readsBeforeCancel = readsBeforeCancel;
            _source = source;
        }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => _data.Length;

        public override long Position
        {
            get => _offset;
            set => throw new NotSupportedException();
        }

        public override async ValueTask<int> ReadAsync(
            Memory<byte> buffer,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (_offset >= _data.Length)
            {
                return 0;
            }

            int count = Math.Min(Math.Min(_chunk, buffer.Length), _data.Length - _offset);
            _data.AsSpan(_offset, count).CopyTo(buffer.Span);
            _offset += count;
            if (++_reads == _readsBeforeCancel)
            {
                _source.Cancel();
            }

            return await Task.FromResult(count).ConfigureAwait(false);
        }

        public override int Read(byte[] buffer, int offset, int count) =>
            ReadAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    /// <summary>Returns a prefix, then interrupts the body so the fetcher must resume by range.</summary>
    private sealed class FaultingStream : Stream
    {
        private readonly byte[] _data;
        private readonly int _prefix;
        private int _offset;
        private bool _interrupted;

        public FaultingStream(byte[] data, int prefix)
        {
            _data = data;
            _prefix = prefix;
        }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => _data.Length;

        public override long Position
        {
            get => _offset;
            set => throw new NotSupportedException();
        }

        public override async ValueTask<int> ReadAsync(
            Memory<byte> buffer,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (_interrupted)
            {
                throw new IOException("Simulated interrupted transfer.");
            }

            if (_offset >= _data.Length)
            {
                return 0;
            }

            int count = Math.Min(Math.Min(_prefix, buffer.Length), _data.Length - _offset);
            _data.AsSpan(_offset, count).CopyTo(buffer.Span);
            _offset += count;
            _interrupted = true;
            return await Task.FromResult(count).ConfigureAwait(false);
        }

        public override int Read(byte[] buffer, int offset, int count) =>
            ReadAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
