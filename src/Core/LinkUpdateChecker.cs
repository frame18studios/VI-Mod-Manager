using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using ViModManager.Models;

namespace ViModManager.Core;

public enum LinkUpdateStatus
{
    Current,
    PossibleUpdate,
    Unknown,
    Unavailable,
}

/// <summary>A read-only result. "Possible" is deliberate: headers can change for reasons other than a new mod version.</summary>
public sealed record LinkUpdate(
    string ModId,
    string Name,
    string Url,
    LinkUpdateStatus Status,
    string Detail);

/// <summary>
/// Re-queries URLs the user already saved when a package was imported. It reads public pages and
/// response headers only: no login, no CAPTCHA bypass, no scraping behind paywalls and no download
/// of the package body.
/// </summary>
public static class LinkUpdateChecker
{
    public static async Task<IReadOnlyList<LinkUpdate>> CheckAsync(
        IEnumerable<ModRecord> mods,
        HttpClient? client = null,
        CancellationToken cancellationToken = default,
        TimeSpan delay = default)
    {
        var results = new List<LinkUpdate>();
        var linked = mods.Where(mod => !string.IsNullOrWhiteSpace(mod.SourceUrl)).ToList();
        if (linked.Count == 0)
        {
            return results;
        }

        TimeSpan pause = delay == default ? TimeSpan.FromMilliseconds(250) : delay;
        bool ownsClient = client is null;
        HttpClient http = client ?? new HttpClient { Timeout = TimeSpan.FromMinutes(2) };
        try
        {
            for (int index = 0; index < linked.Count; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (index > 0 && pause > TimeSpan.Zero)
                {
                    await Task.Delay(pause, cancellationToken).ConfigureAwait(false);
                }

                ModRecord mod = linked[index];
                try
                {
                    Uri source = PackageFetcher.ValidateUrl(mod.SourceUrl);
                    PageProbe probe = await PackageFetcher
                        .ProbeAsync(source.ToString(), cancellationToken, http)
                        .ConfigureAwait(false);
                    if (probe.Download is null)
                    {
                        results.Add(new LinkUpdate(
                            mod.Id, mod.Name, source.ToString(), LinkUpdateStatus.Unavailable,
                            probe.Note ?? "The page does not publish a direct download link."));
                        continue;
                    }

                    LinkHeaders headers = await PackageFetcher
                        .CheckHeadersAsync(probe.Download.ToString(), http, cancellationToken)
                        .ConfigureAwait(false);
                    results.Add(Compare(mod, headers));
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception exception) when (exception is PackageException or HttpRequestException
                    or InvalidOperationException or UriFormatException or IOException)
                {
                    results.Add(new LinkUpdate(
                        mod.Id, mod.Name, mod.SourceUrl, LinkUpdateStatus.Unavailable, exception.Message));
                }
            }
        }
        finally
        {
            if (ownsClient)
            {
                http.Dispose();
            }
        }

        return results;
    }

    public static LinkUpdate Compare(ModRecord mod, LinkHeaders headers)
    {
        bool hasBaseline = mod.SourceETag.Length > 0
            || mod.SourceLastModified.Length > 0
            || mod.SourceLength.HasValue;

        if (!hasBaseline)
        {
            return new LinkUpdate(
                mod.Id, mod.Name, mod.SourceUrl, LinkUpdateStatus.Unknown,
                "No validators were saved with this package. Import it again from the same link to enable checks.");
        }

        if (mod.SourceETag.Length > 0 && headers.ETag is string etag
            && !string.Equals(mod.SourceETag, etag, StringComparison.Ordinal))
        {
            return Changed(mod, headers, "The server's file tag changed.");
        }

        if (mod.SourceLastModified.Length > 0 && headers.LastModified is string modified
            && !string.Equals(mod.SourceLastModified, modified, StringComparison.Ordinal))
        {
            return Changed(mod, headers, "The server's last-modified date changed.");
        }

        if (mod.SourceLength.HasValue && headers.Length is long length && length != mod.SourceLength.Value)
        {
            return Changed(mod, headers, "The published file size changed.");
        }

        return new LinkUpdate(
            mod.Id, mod.Name, mod.SourceUrl, LinkUpdateStatus.Current,
            "No change reported by the source headers. Header checks cannot read version numbers inside a package.");
    }

    private static LinkUpdate Changed(ModRecord mod, LinkHeaders headers, string reason) =>
        new(mod.Id, mod.Name, mod.SourceUrl, LinkUpdateStatus.PossibleUpdate,
            reason + " Open the source page before re-downloading; headers can change for reasons other than a mod update.");
}
