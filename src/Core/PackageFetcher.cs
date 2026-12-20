using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace ViModManager.Core;

public sealed record FetchProgress(long Bytes, long? Total);

/// <summary>
/// Small JSON sidecar stored beside a <c>.part</c> file so an interrupted download can be resumed
/// only after the server confirms the same validator and a consistent byte range.
/// </summary>
public sealed record DownloadState
{
    public string Url { get; set; } = "";
    public string? ETag { get; set; }
    public string? LastModified { get; set; }
    public long Bytes { get; set; }
    public long? Total { get; set; }
    public string Validator { get; set; } = "";
}

/// <summary>Result of looking for a downloadable archive behind a pasted link.</summary>
public sealed record PageProbe(Uri Page, Uri? Download, IReadOnlyList<string> Candidates, string? Note);

/// <summary>A downloaded, structurally validated package that the caller must import or delete.</summary>
/// <param name="Path">A ZIP file or an already-unpacked folder, both accepted by the importer.</param>
public sealed record FetchedPackage(
    string Path,
    string SuggestedName,
    long Bytes,
    string Sha256,
    PackageContents Contents,
    Uri FinalUri,
    string? Note = null,
    string? ETag = null,
    string? LastModified = null);

/// <summary>Read-only response headers used to spot a changed download without fetching its body.</summary>
public sealed record LinkHeaders(Uri FinalUri, string? ETag, string? LastModified, long? Length);

/// <summary>
/// Resolves a pasted link to a downloadable package and fetches it. It never logs in, never runs
/// page scripts and never bypasses a paywall: it reads the page the user pointed at, finds the
/// archive link the page already publishes, then downloads that file over HTTPS with a byte
/// ceiling and full package validation.
/// </summary>
public static class PackageFetcher
{
    public const long DefaultMaxBytes = 64L * 1024 * 1024 * 1024;
    public const int MaxRedirects = 5;
    private const long MinLimitBytes = 64L * 1024 * 1024;
    private const int MaxAttempts = 3;
    private const long ProgressStep = 1024 * 1024;

    // Checkpoints are durable flushes, so they are less frequent than progress updates. At most
    // this many bytes of an interrupted transfer are replayed from the server on resume.
    private const long CheckpointStep = 16 * 1024 * 1024;
    private const int MaxPageBytes = 4 * 1024 * 1024;
    private const int MaxCandidates = 6;
    private const int MaxArchiveHops = 1;

    private static readonly Regex AnchorPattern = new(
        "<a\\b[^>]*?href\\s*=\\s*[\"'](?<href>[^\"']+)[\"'][^>]*>(?<text>.*?)</a>",
        RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled);

    private static readonly Regex TagPattern = new("<[^>]+>", RegexOptions.Compiled);

    /// <summary>A download control with no href: the page fills in the file link with script.</summary>
    private static readonly Regex DownloadControlPattern = new(
        "class\\s*=\\s*[\"'][^\"']*download|<[a-z]+[^>]*\\bdata-[a-z0-9-]*download",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex HrefPattern = new(
        "href\\s*=\\s*[\"'](?<href>[^\"']+)[\"']",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex MediaFireButtonPattern = new(
        "<a\\b[^>]*\\bid\\s*=\\s*[\"']downloadButton[\"'][^>]*>",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex GitHubAssetPattern = new(
        "/releases/(?:[^\"'<>\\s]*/)?download/",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    // GitHub lazy-loads the asset list with <include-fragment src=".../expanded_assets/...">.
    private static readonly Regex IncludeFragmentPattern = new(
        "<include-fragment\\b[^>]*\\bsrc\\s*=\\s*[\"'](?<src>[^\"']+)[\"']",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex DriveIdPattern = new(
        "(?:[?&]id=|/file/d/)(?<id>[A-Za-z0-9_-]+)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex ConfirmPattern = new(
        "[?&]confirm=(?<token>[A-Za-z0-9_-]+)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex LoginMarkerPattern = new(
        "type\\s*=\\s*[\"']password[\"']"
        + "|you\\s+must\\s+(?:be\\s+)?(?:log(?:ged)?|sign(?:ed)?)\\s+in"
        + "|log(?:ged)?\\s+in\\s+to\\s+download|sign(?:ed)?\\s+in\\s+to\\s+download"
        + "|login\\s+required|members\\s+only",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly string[] ArchiveExtensions = { ".zip", ".7z", ".rar", ".oiv" };

    private const string CaptchaNote =
        "That page's download is protected by a Cloudflare CAPTCHA, so the file is only served "
        + "after a browser solves it. Open the page in a browser, let the download finish, then "
        + "import the downloaded file (or paste the file's own link).";

    public static Uri ValidateUrl(string? raw)
    {
        string text = (raw ?? "").Trim();
        if (text.Length == 0)
        {
            throw new PackageException("Enter a download URL.");
        }

        if (!Uri.TryCreate(text, UriKind.Absolute, out Uri? uri))
        {
            throw new PackageException("That is not a valid absolute URL.");
        }

        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            throw new PackageException("Only https:// links are supported.");
        }

        if (!string.IsNullOrEmpty(uri.UserInfo))
        {
            throw new PackageException("URLs with embedded credentials are not supported.");
        }

        if (string.IsNullOrWhiteSpace(uri.Host))
        {
            throw new PackageException("That URL has no host name.");
        }

        return uri;
    }

    /// <summary>
    /// Suggested ceiling for auto mode: a quarter of the free space on the temp/download volume,
    /// clamped to [64 MB, 64 GB]. Never makes a network call or creates a directory.
    /// </summary>
    public static long AutoLimitBytes(string? directory = null)
    {
        try
        {
            string path = string.IsNullOrWhiteSpace(directory) ? Path.GetTempPath() : Path.GetFullPath(directory);
            while (!Directory.Exists(path))
            {
                string? parent = Path.GetDirectoryName(path);
                if (parent is null || string.Equals(parent, path, StringComparison.Ordinal))
                {
                    break;
                }

                path = parent;
            }

            string? root = Path.GetPathRoot(path);
            if (root is null || root.Length == 0)
            {
                return DefaultMaxBytes;
            }

            var drive = new DriveInfo(root);
            if (!drive.IsReady)
            {
                return DefaultMaxBytes;
            }

            long quarter = drive.AvailableFreeSpace / 4;
            return Math.Min(DefaultMaxBytes, Math.Max(MinLimitBytes, quarter));
        }
        catch (Exception exception) when (exception is ArgumentException or IOException
            or UnauthorizedAccessException or NotSupportedException or InvalidOperationException
            or System.Security.SecurityException)
        {
            return DefaultMaxBytes;
        }
    }

    /// <summary>
    /// Parses a queue of links, one per line or semicolon. Invalid entries are returned as errors
    /// instead of discarding the rest of the queue; duplicates are skipped.
    /// </summary>
    public static (IReadOnlyList<Uri> Links, IReadOnlyList<string> Errors) ParseLinks(string? raw)
    {
        var links = new List<Uri>();
        var errors = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string part in (raw ?? "").Split(new[] { '\r', '\n', ';' }, StringSplitOptions.RemoveEmptyEntries))
        {
            string text = part.Trim();
            if (text.Length == 0)
            {
                continue;
            }

            try
            {
                Uri uri = ValidateUrl(text);
                if (seen.Add(uri.ToString()))
                {
                    links.Add(uri);
                }
                else
                {
                    errors.Add($"{text}: duplicate link skipped.");
                }
            }
            catch (PackageException exception)
            {
                errors.Add($"{text}: {exception.Message}");
            }
        }

        return (links, errors);
    }

    /// <summary>
    /// Stable local folder for one source link. Keeping partials here lets a cancelled download
    /// resume when the same link is pasted again, even in a different app session.
    /// </summary>
    public static string DownloadFolderFor(string? url) =>
        Path.Combine(Path.GetTempPath(), "vimm-downloads", DownloadKey(ValidateUrl(url)));

    private static string DownloadKey(Uri uri) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(uri.ToString()))).ToLowerInvariant();

    /// <summary>
    /// Turns a link into an archive URL. A direct archive link is used as-is; known hosts get a
    /// narrow, read-only resolver; every other page keeps the generic scan of published anchors.
    /// </summary>
    public static async Task<PageProbe> ProbeAsync(
        string? raw,
        CancellationToken cancellationToken = default,
        HttpClient? client = null)
    {
        Uri uri = ValidateUrl(raw);
        if (HasArchiveExtension(uri.AbsolutePath) || IsDirectDriveDownload(uri))
        {
            return new PageProbe(uri, uri, Array.Empty<string>(), null);
        }

        bool ownsClient = client is null;
        HttpClient http = client ?? NewClient();
        try
        {
            string html = await ReadPageAsync(http, uri, cancellationToken).ConfigureAwait(false);
            bool captcha = IsCaptchaGate(html);
            bool knownHost = HasKnownHost(uri);
            bool loginGate = knownHost && LoginMarkerPattern.IsMatch(html);
            bool blocked = loginGate || (captcha && knownHost);
            var ordered = RankCandidates(uri, html);
            List<string> candidates = ordered.Select(item => item.Url).ToList();

            // Resolvers only read what the page itself publishes. Known hosts with a gate refuse
            // outright; other pages keep the old behaviour of trying a link already in the HTML.
            Uri? resolved;
            if (blocked)
            {
                resolved = null;
            }
            else if (IsHost(uri, "github.com")
                     && uri.AbsolutePath.Contains("/releases", StringComparison.OrdinalIgnoreCase))
            {
                // A release can publish several builds (and an index lists several releases), so
                // collect them all and let the caller choose instead of silently taking the first.
                List<Uri> options = await CollectGitHubOptionsAsync(uri, html, http, cancellationToken)
                    .ConfigureAwait(false);
                if (options.Count > 0)
                {
                    candidates = options.Select(item => item.ToString())
                        .Concat(candidates)
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .ToList();
                    resolved = options.FirstOrDefault(IsArchiveUri);
                }
                else
                {
                    resolved = null;
                }
            }
            else
            {
                resolved = await ResolveHostDownloadAsync(uri, html, http, cancellationToken).ConfigureAwait(false);
            }

            Uri? download = blocked ? null : resolved ?? BestArchive(ordered);

            if (download is null && !blocked && !captcha && ordered.Count > 0 && ordered[0].Score >= 6)
            {
                download = new Uri(ordered[0].Url);
            }

            string? note = download is null
                ? captcha
                    ? CaptchaNote
                    : ordered.Count == 0
                        ? DownloadControlPattern.IsMatch(html)
                            ? "That page builds its download button with script, so the file link is not in the page this tool reads. "
                                + "Open it in a browser, let the download finish, then import the downloaded file."
                            : "That page does not publish a direct archive link this tool can read. Open it, then paste the file link."
                        : "That page links downloads through a button this tool cannot follow without signing in. Open it, then paste the file link."
                : null;

            return new PageProbe(uri, download, candidates, note);
        }
        finally
        {
            if (ownsClient)
            {
                http.Dispose();
            }
        }
    }

    /// <summary>
    /// Reads only response headers, falling back to a header-only GET when a server refuses HEAD.
    /// Redirects stay on HTTPS and the body is never read, so this cannot download a package.
    /// </summary>
    public static async Task<LinkHeaders> CheckHeadersAsync(
        string? raw,
        HttpClient? client = null,
        CancellationToken cancellationToken = default)
    {
        Uri uri = ValidateUrl(raw);
        bool ownsClient = client is null;
        HttpClient http = client ?? NewClient();
        bool useGet = false;
        int redirects = 0;
        try
        {
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                using var request = new HttpRequestMessage(useGet ? HttpMethod.Get : HttpMethod.Head, uri);
                using HttpResponseMessage response = await http
                    .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                    .ConfigureAwait(false);

                if (IsRedirect(response.StatusCode))
                {
                    if (++redirects > MaxRedirects)
                    {
                        throw new PackageException($"The link redirected more than {MaxRedirects} times.");
                    }

                    Uri? next = response.Headers.Location is null
                        ? null
                        : new Uri(uri, response.Headers.Location);
                    if (next is null || !string.Equals(next.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
                    {
                        throw new PackageException("The link redirected somewhere that cannot be checked.");
                    }

                    uri = next;
                    continue;
                }

                if (!useGet && response.StatusCode is HttpStatusCode.MethodNotAllowed
                    or HttpStatusCode.NotImplemented or HttpStatusCode.BadRequest)
                {
                    useGet = true;
                    continue;
                }

                if (!response.IsSuccessStatusCode)
                {
                    throw new PackageException(
                        $"The link returned {(int)response.StatusCode} {response.ReasonPhrase}.");
                }

                return new LinkHeaders(
                    uri,
                    response.Headers.ETag?.Tag,
                    response.Content.Headers.LastModified?.ToString("R", CultureInfo.InvariantCulture),
                    response.Content.Headers.ContentLength);
            }
        }
        finally
        {
            if (ownsClient)
            {
                http.Dispose();
            }
        }
    }

    public static async Task<FetchedPackage> DownloadAsync(
        string url,
        string directory,
        IProgress<FetchProgress>? progress = null,
        CancellationToken cancellationToken = default,
        HttpClient? client = null,
        long maxBytes = DefaultMaxBytes,
        bool resume = true)
    {
        Uri uri = ValidateUrl(url);
        if (maxBytes <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxBytes));
        }

        Directory.CreateDirectory(directory);
        bool ownsClient = client is null;
        HttpClient http = client ?? NewClient();

        // The format is decided by content, so the partial name must not claim an extension.
        string part = PartialPath(directory, uri);
        string sidecar = part + ".json";
        if (!resume)
        {
            ResetPartial(part, sidecar);
        }

        DownloadState? state = resume ? LoadState(part, sidecar, uri) : null;
        int streamRetries = 0;
        try
        {
            Uri effective = uri;
            int redirects = 0;
            int hops = 0;
            long? rangeStart = state?.Bytes > 0 ? state.Bytes : null;
            string? etag = state?.ETag;
            string? lastModified = state?.LastModified;

            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                long? start = rangeStart;
                using HttpResponseMessage response = await SendWithRetryAsync(
                    () => NewDownloadRequest(effective, start, etag, lastModified),
                    http,
                    cancellationToken).ConfigureAwait(false);

                if (IsRedirect(response.StatusCode))
                {
                    if (++redirects > MaxRedirects)
                    {
                        throw new PackageException($"The link redirected more than {MaxRedirects} times.");
                    }

                    Uri? next = response.Headers.Location is null ? null : new Uri(effective, response.Headers.Location);
                    if (next is null)
                    {
                        throw new PackageException("The server sent a redirect without a destination.");
                    }

                    if (!string.Equals(next.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
                    {
                        throw new PackageException("The link redirected to a non-HTTPS address, so the download was stopped.");
                    }

                    // Validators belong to the old address; start clean at the new one.
                    ResetPartial(part, sidecar);
                    state = null;
                    rangeStart = null;
                    etag = null;
                    lastModified = null;
                    effective = next;
                    continue;
                }

                if (response.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable && start.HasValue)
                {
                    ResetPartial(part, sidecar);
                    state = null;
                    rangeStart = null;
                    etag = null;
                    lastModified = null;
                    continue;
                }

                if (!response.IsSuccessStatusCode)
                {
                    if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                    {
                        throw new PackageException(
                            $"The server refused the download ({(int)response.StatusCode} {response.ReasonPhrase}). "
                            + "A link that needs a login, a CAPTCHA or a one-time ticket cannot be fetched here: "
                            + "open the page in a browser, then import the downloaded file.");
                    }

                    throw new PackageException(
                        $"The server returned {(int)response.StatusCode} {response.ReasonPhrase}.");
                }

                etag = response.Headers.ETag?.Tag ?? etag;
                lastModified = response.Content.Headers.LastModified?.ToString("R", CultureInfo.InvariantCulture)
                    ?? lastModified;
                string validator = MakeValidator(etag, lastModified);

                bool partial = response.StatusCode == HttpStatusCode.PartialContent;
                bool validatorPublished = response.Headers.ETag is not null
                    || response.Content.Headers.LastModified is not null;
                bool restart = partial && start.HasValue
                    && (!validatorPublished
                        || !SameValidator(state, etag, lastModified)
                        || response.Content.Headers.ContentRange is not { Unit: "bytes", From: long from } range
                        || range.From != start.Value
                        || (range.To is long to && to + 1 < start.Value));

                if (restart)
                {
                    ResetPartial(part, sidecar);
                    state = null;
                    rangeStart = null;
                    etag = null;
                    lastModified = null;
                    continue;
                }

                if (!partial && start.HasValue)
                {
                    // Range was ignored: use the 200 response already in hand as a fresh download.
                    ResetPartial(part, sidecar);
                    state = null;
                    rangeStart = null;
                }

                bool appending = partial && start.HasValue;
                if (!appending)
                {
                    rangeStart = null;
                }

                // Some sites link to an interstitial page that publishes the file. Follow exactly one
                // extra hop instead of failing with "not a ZIP".
                if (IsHtml(response.Content.Headers.ContentType?.MediaType) && hops < MaxArchiveHops)
                {
                    ResetPartial(part, sidecar);
                    state = null;
                    rangeStart = null;
                    etag = null;
                    lastModified = null;
                    string page = await ReadTextLimitedAsync(response.Content, cancellationToken).ConfigureAwait(false);
                    Uri? deeper = BestArchive(RankCandidates(effective, page));
                    if (deeper is not null)
                    {
                        effective = deeper;
                        hops++;
                        continue;
                    }

                    throw new PackageException(IsCaptchaGate(page)
                        ? CaptchaNote
                        : "That link returned a web page with no archive link this tool can follow. "
                            + "Open it in a browser and paste the file's own link.");
                }

                long offset = appending ? start!.Value : 0;
                long? declared = appending
                    ? response.Content.Headers.ContentRange?.Length
                        ?? (response.Content.Headers.ContentLength is long partialLength
                            ? offset + partialLength
                            : null)
                    : response.Content.Headers.ContentLength;
                if (declared is long length && length > maxBytes)
                {
                    throw new PackageException(
                        $"That download is {FormatBytes(length)}, which is larger than the {FormatBytes(maxBytes)} limit.");
                }

                using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                if (appending)
                {
                    // The resumed prefix is hashed as a stream too: the sidecar never supplies a hash.
                    try
                    {
                        await HashPrefixAsync(part, offset, hash, cancellationToken).ConfigureAwait(false);
                    }
                    catch (IOException)
                    {
                        ResetPartial(part, sidecar);
                        state = null;
                        rangeStart = null;
                        etag = null;
                        lastModified = null;
                        continue;
                    }
                }

                long total = offset;
                long committed = offset;
                long reported = offset;
                long persisted = offset;
                bool retryBody = false;
                await using (Stream source = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false))
                await using (var target = new FileStream(
                    part,
                    appending ? FileMode.Append : FileMode.Create,
                    FileAccess.Write,
                    FileShare.Read))
                {
                    // Only bytes that reached the file and were appended to the rolling hash may
                    // be checkpointed. A sidecar that points past the real partial would silently
                    // hash zeros on resume, so the flush happens before the state is written.
                    async Task CheckpointAsync(bool force)
                    {
                        if (!force && committed - persisted < CheckpointStep && committed != declared)
                        {
                            return;
                        }

                        await FlushForCheckpointAsync(target).ConfigureAwait(false);
                        persisted = committed;
                        PersistState(sidecar, new DownloadState
                        {
                            Url = uri.ToString(),
                            ETag = etag,
                            LastModified = lastModified,
                            Bytes = committed,
                            Total = declared,
                            Validator = validator,
                        });
                    }

                    var buffer = new byte[81920];
                    int read;
                    try
                    {
                        while ((read = await source.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
                        {
                            total += read;
                            if (total > maxBytes)
                            {
                                throw new PackageException(
                                    $"The download exceeded the {FormatBytes(maxBytes)} limit and was stopped.");
                            }

                            // A cancelled or faulted write can leave extra bytes in the partial
                            // file. The sidecar still stops at the last byte we hashed, and
                            // LoadState truncates any surplus before the next range request.
                            await target.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                            hash.AppendData(buffer, 0, read);
                            committed += read;
                            await CheckpointAsync(force: false).ConfigureAwait(false);

                            if (committed - reported >= ProgressStep || committed == declared)
                            {
                                reported = committed;
                                progress?.Report(new FetchProgress(committed, declared));
                            }
                        }

                        await target.FlushAsync(cancellationToken).ConfigureAwait(false);
                        target.Flush(true);
                    }
                    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                    {
                        await CheckpointAsync(force: true).ConfigureAwait(false);
                        throw;
                    }
                    catch (Exception exception) when (IsTransient(exception, cancellationToken) && streamRetries < MaxAttempts - 1)
                    {
                        streamRetries++;
                        await CheckpointAsync(force: true).ConfigureAwait(false);
                        retryBody = true;
                    }
                }

                if (retryBody)
                {
                    state = LoadState(part, sidecar, uri);
                    rangeStart = state?.Bytes;
                    etag = state?.ETag;
                    lastModified = state?.LastModified;
                    await Task.Delay(Backoff(streamRetries), cancellationToken).ConfigureAwait(false);
                    continue;
                }

                progress?.Report(new FetchProgress(committed, declared ?? committed));
                string digest = Convert.ToHexString(hash.GetHashAndReset());
                string suggested = SuggestName(response, effective);
                ArchiveKind kind = Archives.Detect(part);
                long size = new FileInfo(part).Length;
                string named = Path.Combine(directory, SafeFileName(suggested));

                if (kind == ArchiveKind.Zip)
                {
                    PackageContents zipContents = Packages.Inspect(part);
                    string path = MoveTo(part, named);
                    TryDelete(sidecar);
                    return new FetchedPackage(
                        path, Path.GetFileName(path), size, digest, zipContents, effective,
                        ETag: etag, LastModified: lastModified);
                }

                if (kind is ArchiveKind.SevenZip or ArchiveKind.Rar)
                {
                    // The package layer reads ZIP only, so foreign containers are unpacked once here
                    // and the importer receives a folder.
                    string folder = Path.Combine(directory, "unpacked");
                    Archives.ExtractTo(part, folder, cancellationToken);
                    PackageContents unpacked = Packages.InspectFolder(folder);
                    string extension = kind == ArchiveKind.Rar ? ".rar" : ".7z";
                    TryDelete(part);
                    TryDelete(sidecar);
                    return new FetchedPackage(
                        folder,
                        EnsureExtension(suggested, extension),
                        size,
                        digest,
                        unpacked,
                        effective,
                        $"{Archives.Label(kind)} unpacked",
                        etag,
                        lastModified);
                }

                if (LooksLikeHtml(part, response.Content.Headers.ContentType?.MediaType))
                {
                    throw new PackageException(
                        "That link returned a web page, not a file. Open it in a browser and paste the file's own link.");
                }

                // A mod can be any single file: a JSON config, a save, a script, a texture. The
                // importer wraps it as a one-file package, so the name has to survive the download.
                string single = MoveTo(part, named);
                TryDelete(sidecar);
                var singleContents = new PackageContents();
                singleContents.Entries.Add(Path.GetFileName(single));
                return new FetchedPackage(
                    single,
                    Path.GetFileName(single),
                    size,
                    digest,
                    singleContents,
                    effective,
                    "single file",
                    etag,
                    lastModified);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Cancellation is immediate and deliberately leaves the partial for a later resume.
            throw;
        }
        catch
        {
            ResetPartial(part, sidecar);
            throw;
        }
        finally
        {
            if (ownsClient)
            {
                http.Dispose();
            }
        }
    }

    public static string FormatBytes(long bytes)
    {
        string[] units = { "B", "KB", "MB", "GB", "TB" };
        double value = bytes;
        int unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }

        return unit == 0
            ? $"{value:0} {units[unit]}"
            : $"{value:0.#} {units[unit]}";
    }

    // ---- read-only host resolvers ----------------------------------------

    private static bool IsHost(Uri uri, string host) =>
        uri.Host.Equals(host, StringComparison.OrdinalIgnoreCase)
        || uri.Host.Equals("www." + host, StringComparison.OrdinalIgnoreCase);

    private static bool HasKnownHost(Uri uri) =>
        IsHost(uri, "github.com") || IsHost(uri, "mediafire.com") || IsHost(uri, "drive.google.com");

    private static bool IsDirectDriveDownload(Uri uri) =>
        IsHost(uri, "drive.google.com")
        && uri.AbsolutePath.EndsWith("/uc", StringComparison.OrdinalIgnoreCase)
        && uri.Query.Contains("export=download", StringComparison.OrdinalIgnoreCase)
        && DriveIdPattern.Match(uri.Query).Success;

    private static async Task<Uri?> ResolveHostDownloadAsync(
        Uri page,
        string html,
        HttpClient http,
        CancellationToken cancellationToken)
    {

        if (IsHost(page, "mediafire.com"))
        {
            return ResolveMediaFire(page, html);
        }

        if (IsHost(page, "drive.google.com"))
        {
            return ResolveDrive(page, html);
        }

        return null;
    }

    private static bool IsArchiveUri(Uri uri) => HasArchiveExtension(uri.AbsolutePath);

    /// <summary>
    /// Every asset a GitHub release publishes (from the page and its lazy expanded-assets
    /// fragment), archives first, followed by the release pages linked from a releases index.
    /// Read-only; no script runs and nothing is signed in.
    /// </summary>
    private static async Task<List<Uri>> CollectGitHubOptionsAsync(
        Uri page,
        string html,
        HttpClient http,
        CancellationToken cancellationToken)
    {
        var assets = new List<Uri>();
        AddGitHubAssets(page, html, assets);

        string? fragmentHtml = null;
        foreach (Match match in IncludeFragmentPattern.Matches(html))
        {
            Uri? fragment = AbsoluteHttps(page, WebUtility.HtmlDecode(match.Groups["src"].Value));
            if (fragment is null
                || !fragment.AbsolutePath.Contains("/expanded_assets/", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            fragmentHtml = await ReadPageAsync(http, fragment, cancellationToken).ConfigureAwait(false);
            AddGitHubAssets(fragment, fragmentHtml, assets);
            break;
        }

        if (fragmentHtml is null)
        {
            foreach (Match match in AnchorPattern.Matches(html))
            {
                Uri? fragment = AbsoluteHttps(page, WebUtility.HtmlDecode(match.Groups["href"].Value));
                if (fragment is null
                    || !fragment.AbsolutePath.Contains("/expanded_assets/", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                fragmentHtml = await ReadPageAsync(http, fragment, cancellationToken).ConfigureAwait(false);
                AddGitHubAssets(fragment, fragmentHtml, assets);
                break;
            }
        }

        var options = new List<Uri>();
        options.AddRange(assets.Where(IsArchiveUri));
        options.AddRange(assets.Where(asset => !IsArchiveUri(asset)));

        // The releases index links each version; offer those pages too so the user can pick one.
        foreach (Match match in AnchorPattern.Matches(html))
        {
            Uri? absolute = AbsoluteHttps(page, WebUtility.HtmlDecode(match.Groups["href"].Value));
            if (absolute is null
                || !IsHost(absolute, "github.com")
                || !absolute.AbsolutePath.Contains("/releases/tag/", StringComparison.OrdinalIgnoreCase)
                || absolute.Equals(page))
            {
                continue;
            }

            options.Add(absolute);
        }

        return options.Distinct().Take(12).ToList();
    }

    private static void AddGitHubAssets(Uri page, string html, List<Uri> assets)
    {
        foreach (Match match in AnchorPattern.Matches(html))
        {
            Uri? absolute = AbsoluteHttps(page, WebUtility.HtmlDecode(match.Groups["href"].Value));
            if (absolute is null
                || !GitHubAssetPattern.IsMatch(absolute.AbsolutePath)
                || IsSourceArchive(absolute, match.Groups["text"].Value)
                || assets.Contains(absolute))
            {
                continue;
            }

            assets.Add(absolute);
        }
    }

    private static bool IsSourceArchive(Uri candidate, string label)
    {
        string text = WebUtility.HtmlDecode(TagPattern.Replace(label, " "));
        return text.Contains("source code", StringComparison.OrdinalIgnoreCase)
            || candidate.AbsolutePath.Contains("/archive/", StringComparison.OrdinalIgnoreCase)
            || candidate.AbsolutePath.Contains("source.zip", StringComparison.OrdinalIgnoreCase)
            || candidate.AbsolutePath.Contains("-source.", StringComparison.OrdinalIgnoreCase);
    }

    private static Uri? ResolveMediaFire(Uri page, string html)
    {
        if (IsCaptchaGate(html) || LoginMarkerPattern.IsMatch(html))
        {
            return null;
        }

        foreach (Match button in MediaFireButtonPattern.Matches(html))
        {
            foreach (Match href in HrefPattern.Matches(button.Value))
            {
                Uri? absolute = AbsoluteHttps(page, WebUtility.HtmlDecode(href.Groups["href"].Value));
                if (absolute is not null)
                {
                    return absolute;
                }
            }
        }

        return null;
    }

    private static Uri? ResolveDrive(Uri page, string html)
    {
        if (IsCaptchaGate(html) || LoginMarkerPattern.IsMatch(html))
        {
            return null;
        }

        Match id = DriveIdPattern.Match(page.PathAndQuery);
        if (!id.Success)
        {
            id = DriveIdPattern.Match(html);
        }

        if (!id.Success)
        {
            return null;
        }

        string url = "https://drive.google.com/uc?export=download&id=" + Uri.EscapeDataString(id.Groups["id"].Value);
        Match confirm = ConfirmPattern.Match(html);
        if (confirm.Success)
        {
            url += "&confirm=" + Uri.EscapeDataString(confirm.Groups["token"].Value);
        }

        return new Uri(url);
    }

    private static Uri? AbsoluteHttps(Uri page, string href)
    {
        string text = (href ?? "").Trim();
        if (text.Length == 0
            || text.StartsWith('#')
            || text.StartsWith("javascript:", StringComparison.OrdinalIgnoreCase)
            || text.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        if (!Uri.TryCreate(page, text, out Uri? absolute)
            || !string.Equals(absolute.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
            || !string.IsNullOrEmpty(absolute.UserInfo))
        {
            return null;
        }

        return absolute;
    }

    // ---- resume state -----------------------------------------------------

    private static string PartialPath(string directory, Uri uri) =>
        Path.Combine(directory, "download-" + DownloadKey(uri) + ".part");

    private static DownloadState? LoadState(string part, string sidecar, Uri uri)
    {
        try
        {
            if (!File.Exists(part) || !File.Exists(sidecar))
            {
                TryDelete(sidecar);
                return null;
            }

            DownloadState? state = JsonSerializer.Deserialize<DownloadState>(File.ReadAllText(sidecar));
            long length = new FileInfo(part).Length;
            if (state is null
                || !string.Equals(state.Url, uri.ToString(), StringComparison.Ordinal)
                || state.Bytes <= 0
                || string.IsNullOrEmpty(state.Validator)
                || state.Bytes > length)
            {
                ResetPartial(part, sidecar);
                return null;
            }

            if (length > state.Bytes)
            {
                using var stream = new FileStream(part, FileMode.Open, FileAccess.Write, FileShare.Read);
                stream.SetLength(state.Bytes);
            }

            return state;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
            or JsonException or NotSupportedException or ArgumentException)
        {
            ResetPartial(part, sidecar);
            return null;
        }
    }

    private static void PersistState(string sidecar, DownloadState state)
    {
        string? directory = Path.GetDirectoryName(sidecar);
        if (directory is null)
        {
            return;
        }

        string temporary = Path.Combine(
            directory, $".{Path.GetFileName(sidecar)}-{Guid.NewGuid():N}.tmp");
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var writer = new StreamWriter(stream))
            {
                writer.Write(JsonSerializer.Serialize(state));
            }

            File.Move(temporary, sidecar, true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            TryDelete(temporary);
        }
    }

    private static void ResetPartial(string part, string sidecar)
    {
        TryDelete(part);
        TryDelete(sidecar);
        TryDelete(sidecar + ".tmp");
    }

    private static async Task FlushForCheckpointAsync(FileStream target)
    {
        try
        {
            await target.FlushAsync(CancellationToken.None).ConfigureAwait(false);

            // FlushAsync only clears the managed buffer. A crash before the OS writes the page
            // cache would otherwise leave a valid sidecar pointing at bytes that are still
            // zeros in the partial file, so force the bytes to stable storage first.
            target.Flush(true);
        }
        catch (Exception exception) when (exception is IOException or ObjectDisposedException
            or NotSupportedException or UnauthorizedAccessException)
        {
            // The checkpoint is best effort; a failed partial can always be restarted cleanly.
        }
    }

    private static async Task HashPrefixAsync(
        string part,
        long count,
        IncrementalHash hash,
        CancellationToken cancellationToken)
    {
        await using var stream = new FileStream(part, FileMode.Open, FileAccess.Read, FileShare.Read);
        var buffer = new byte[81920];
        long remaining = count;
        while (remaining > 0)
        {
            int wanted = (int)Math.Min(buffer.Length, remaining);
            int read = await stream.ReadAsync(buffer.AsMemory(0, wanted), cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                throw new IOException("The resumed file is shorter than its recorded size.");
            }

            hash.AppendData(buffer, 0, read);
            remaining -= read;
        }
    }

    private static string MakeValidator(string? etag, string? lastModified) =>
        string.IsNullOrEmpty(etag) && string.IsNullOrEmpty(lastModified)
            ? ""
            : (etag ?? "") + "|" + (lastModified ?? "");

    private static bool SameValidator(DownloadState? state, string? etag, string? lastModified)
    {
        if (state is null || string.IsNullOrEmpty(state.Validator))
        {
            return false;
        }

        return !string.IsNullOrEmpty(state.ETag) || !string.IsNullOrEmpty(etag)
            ? string.Equals(state.ETag, etag, StringComparison.Ordinal)
            : string.Equals(state.LastModified, lastModified, StringComparison.Ordinal);
    }

    // ---- request, retry and validation ------------------------------------

    private static HttpRequestMessage NewDownloadRequest(
        Uri uri,
        long? start,
        string? etag,
        string? lastModified)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, uri);
        if (start.HasValue)
        {
            request.Headers.Range = new RangeHeaderValue(start.Value, null);
            if (!string.IsNullOrEmpty(etag) && EntityTagHeaderValue.TryParse(etag, out EntityTagHeaderValue? tag))
            {
                request.Headers.IfRange = new RangeConditionHeaderValue(tag);
            }
            else if (!string.IsNullOrEmpty(lastModified)
                && DateTimeOffset.TryParse(
                    lastModified,
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.None,
                    out DateTimeOffset date))
            {
                request.Headers.IfRange = new RangeConditionHeaderValue(date);
            }
        }

        return request;
    }

    private static async Task<HttpResponseMessage> SendWithRetryAsync(
        Func<HttpRequestMessage> requestFactory,
        HttpClient http,
        CancellationToken cancellationToken)
    {
        for (int attempt = 1; ; attempt++)
        {
            HttpResponseMessage? response = null;
            try
            {
                using HttpRequestMessage request = requestFactory();
                response = await http
                    .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                    .ConfigureAwait(false);

                if (!IsTransient(response.StatusCode) || attempt >= MaxAttempts)
                {
                    return response;
                }

                TimeSpan delay = RetryDelay(response, attempt);
                response.Dispose();
                response = null;
                await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (IsTransient(exception, cancellationToken) && attempt < MaxAttempts)
            {
                response?.Dispose();
                await Task.Delay(Backoff(attempt), cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private static bool IsTransient(HttpStatusCode status) =>
        status is HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests
        || (int)status is >= 500 and <= 599;

    private static bool IsTransient(Exception exception, CancellationToken cancellationToken) =>
        exception is HttpRequestException or IOException or TimeoutException
        // HttpClient reports its own timeout as a TaskCanceledException; a caller cancellation
        // (token already signalled) must still stop immediately.
        || (exception is TaskCanceledException && !cancellationToken.IsCancellationRequested);

    private static TimeSpan RetryDelay(HttpResponseMessage response, int attempt)
    {
        if (response.Headers.RetryAfter is RetryConditionHeaderValue retryAfter)
        {
            if (retryAfter.Delta is TimeSpan delta && delta >= TimeSpan.Zero)
            {
                return CapDelay(delta);
            }

            if (retryAfter.Date is DateTimeOffset date)
            {
                TimeSpan wait = date - DateTimeOffset.UtcNow;
                if (wait > TimeSpan.Zero)
                {
                    return CapDelay(wait);
                }
            }
        }

        return Backoff(attempt);
    }

    private static TimeSpan Backoff(int attempt) =>
        TimeSpan.FromMilliseconds(100 * (1 << Math.Min(Math.Max(attempt - 1, 0), 4)));

    private static TimeSpan CapDelay(TimeSpan delay) =>
        delay > TimeSpan.FromSeconds(2) ? TimeSpan.FromSeconds(2) : delay;

    private static HttpClient NewClient() => new(new HttpClientHandler
    {
        AllowAutoRedirect = false,
    })
    {
        Timeout = TimeSpan.FromMinutes(30),
    };

    private static async Task<string> ReadPageAsync(HttpClient http, Uri uri, CancellationToken cancellationToken)
    {
        int redirects = 0;
        while (true)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            request.Headers.Accept.ParseAdd("text/html,application/xhtml+xml");
            using HttpResponseMessage response = await http
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                .ConfigureAwait(false);

            if (IsRedirect(response.StatusCode))
            {
                if (++redirects > MaxRedirects)
                {
                    throw new PackageException($"The page redirected more than {MaxRedirects} times.");
                }

                Uri? next = response.Headers.Location is null ? null : new Uri(uri, response.Headers.Location);
                if (next is null || !string.Equals(next.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
                {
                    throw new PackageException("The page redirected somewhere that cannot be read.");
                }

                uri = next;
                continue;
            }

            if (!response.IsSuccessStatusCode)
            {
                throw new PackageException(
                    $"That page returned {(int)response.StatusCode}. Open the link in a browser to check it.");
            }

            await using Stream stream = await response.Content
                .ReadAsStreamAsync(cancellationToken)
                .ConfigureAwait(false);
            using var reader = new StreamReader(stream, Encoding.UTF8, true, 81920);
            var builder = new StringBuilder();
            var buffer = new char[81920];
            int read;
            while ((read = await reader.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
            {
                builder.Append(buffer, 0, read);
                if (builder.Length > MaxPageBytes)
                {
                    break;
                }
            }

            return builder.ToString();
        }
    }

    /// <summary>An HTML error page must never be imported as a "single file" mod.</summary>
    private static bool LooksLikeHtml(string path, string? mediaType)
    {
        if (IsHtml(mediaType))
        {
            return true;
        }

        try
        {
            using var stream = File.OpenRead(path);
            var buffer = new byte[512];
            int read = stream.Read(buffer);
            string head = Encoding.UTF8.GetString(buffer, 0, read).TrimStart('\uFEFF', ' ', '\t', '\r', '\n');
            return head.StartsWith("<!doctype html", StringComparison.OrdinalIgnoreCase)
                || head.StartsWith("<html", StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static string SafeFileName(string name)
    {
        var builder = new StringBuilder();
        foreach (char character in name)
        {
            builder.Append(character is '<' or '>' or ':' or '"' or '/' or '\\' or '|' or '?' or '*'
                || char.IsControl(character)
                ? '-'
                : character);
        }

        string safe = builder.ToString().Trim(' ', '.');
        return safe.Length == 0 ? "download.bin" : safe;
    }

    /// <summary>Gives the download the server's file name without overwriting anything in the temp folder.</summary>
    private static string MoveTo(string source, string destination)
    {
        if (string.Equals(source, destination, StringComparison.OrdinalIgnoreCase))
        {
            return source;
        }

        string unique = destination;
        string folder = Path.GetDirectoryName(destination)!;
        string stem = Path.GetFileNameWithoutExtension(destination);
        string extension = Path.GetExtension(destination);
        int suffix = 1;
        while (File.Exists(unique))
        {
            unique = Path.Combine(folder, $"{stem}-{suffix++}{extension}");
        }

        File.Move(source, unique);
        return unique;
    }

    private static async Task<string> ReadTextLimitedAsync(HttpContent content, CancellationToken cancellationToken)
    {
        await using Stream stream = await content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var reader = new StreamReader(stream, Encoding.UTF8, true, 81920);
        var builder = new StringBuilder();
        var buffer = new char[81920];
        int read;
        while ((read = await reader.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
        {
            builder.Append(buffer, 0, read);
            if (builder.Length > MaxPageBytes)
            {
                break;
            }
        }

        return builder.ToString();
    }

    private static int Score(Uri candidate, string text)
    {
        string url = candidate.ToString().ToLowerInvariant();
        string label = text.ToLowerInvariant();
        int score = 0;

        if (HasArchiveExtension(candidate.AbsolutePath))
        {
            score += 12;
        }

        // A ZIP is the only format the package layer reads directly, so it wins a tie.
        if (candidate.AbsolutePath.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
        {
            score += 2;
        }

        if (url.Contains("download") || label.Contains("download"))
        {
            score += 6;
        }

        if (url.Contains("/files/") || url.Contains("/file/") || url.Contains("/mods/") || url.Contains("attachment"))
        {
            score += 3;
        }

        if (ArchiveExtensions.Any(extension => label.Contains(extension)))
        {
            score += 4;
        }

        if (url.Contains("login") || url.Contains("signin") || url.Contains("sign-in")
            || url.Contains("register") || url.Contains("premium") || url.Contains("cart")
            || url.Contains("checkout") || url.Contains("donate") || url.Contains("privacy")
            || url.Contains("terms") || url.Contains("contact") || url.Contains("/user/"))
        {
            score -= 20;
        }

        return score;
    }

    private static bool HasArchiveExtension(string path) =>
        ArchiveExtensions.Any(extension =>
            path.EndsWith(extension, StringComparison.OrdinalIgnoreCase));

    /// <summary>A download that only unlocks after a human check cannot be fetched headless.</summary>
    private static bool IsCaptchaGate(string html) =>
        html.Contains("challenges.cloudflare.com/turnstile", StringComparison.OrdinalIgnoreCase)
        || html.Contains("cf-turnstile", StringComparison.OrdinalIgnoreCase)
        || html.Contains("g-recaptcha", StringComparison.OrdinalIgnoreCase)
        || html.Contains("google.com/recaptcha", StringComparison.OrdinalIgnoreCase)
        || html.Contains("hcaptcha.com", StringComparison.OrdinalIgnoreCase);

    private static bool IsHtml(string? mediaType) =>
        mediaType is not null
        && (mediaType.StartsWith("text/html", StringComparison.OrdinalIgnoreCase)
            || mediaType.StartsWith("application/xhtml", StringComparison.OrdinalIgnoreCase));

    /// <summary>Ranks every anchor on a page once, so the probe and the download share the logic.</summary>
    private static List<(string Url, int Score)> RankCandidates(Uri page, string html)
    {
        var scored = new List<(string Url, int Score)>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (Match match in AnchorPattern.Matches(html))
        {
            string href = WebUtility.HtmlDecode(match.Groups["href"].Value).Trim();
            if (href.Length == 0
                || href.StartsWith('#')
                || href.StartsWith("javascript:", StringComparison.OrdinalIgnoreCase)
                || href.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (!Uri.TryCreate(page, href, out Uri? absolute)
                || !string.Equals(absolute.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            string text = WebUtility.HtmlDecode(TagPattern.Replace(match.Groups["text"].Value, " ")).Trim();
            int score = Score(absolute, text);
            if (score <= 0 || !seen.Add(absolute.ToString()))
            {
                continue;
            }

            scored.Add((absolute.ToString(), score));
        }

        return scored
            .OrderByDescending(item => item.Score)
            .ThenBy(item => item.Url.Length)
            .Take(MaxCandidates)
            .ToList();
    }

    /// <summary>First ranked link that already points at a supported archive, query strings included.</summary>
    private static Uri? BestArchive(IReadOnlyList<(string Url, int Score)> ordered)
    {
        foreach (var item in ordered)
        {
            if (!Uri.TryCreate(item.Url, UriKind.Absolute, out Uri? candidate))
            {
                continue;
            }

            if (HasArchiveExtension(candidate.AbsolutePath)
                || ArchiveExtensions.Any(extension =>
                    candidate.Query.Contains(extension, StringComparison.OrdinalIgnoreCase)))
            {
                return candidate;
            }
        }

        return null;
    }

    private static string EnsureExtension(string name, string extension) =>
        name.EndsWith(extension, StringComparison.OrdinalIgnoreCase) ? name : name + extension;

    private static bool IsRedirect(HttpStatusCode status) => status is
        HttpStatusCode.MovedPermanently or HttpStatusCode.Found or HttpStatusCode.SeeOther
        or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect;

    private static string SuggestName(HttpResponseMessage response, Uri uri)
    {
        string? name = response.Content.Headers.ContentDisposition?.FileNameStar
            ?? response.Content.Headers.ContentDisposition?.FileName;
        name = name?.Trim().Trim('"');
        if (string.IsNullOrWhiteSpace(name))
        {
            name = Uri.UnescapeDataString(Path.GetFileName(uri.LocalPath));
        }

        var builder = new StringBuilder();
        foreach (char character in name ?? "")
        {
            builder.Append(character is '<' or '>' or ':' or '"' or '/' or '\\' or '|' or '?' or '*'
                || char.IsControl(character)
                ? '-'
                : character);
        }

        string safe = builder.ToString().Trim(' ', '.');
        if (safe.Length == 0)
        {
            safe = "download";
        }

        return safe;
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
            // The caller's temp directory is cleaned up separately.
        }
    }
}
