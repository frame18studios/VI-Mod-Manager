using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using ViModManager.Models;

namespace ViModManager.Core;

/// <summary>Outcome of an explicit update attempt. Nothing is downloaded unless the caller asks.</summary>
public sealed record ModUpdateResult(LinkUpdate Check, ModRecord? Updated, string Message);

/// <summary>
/// Checks saved source links and, only on an explicit call, downloads and replaces a package.
/// The check is read-only. The update re-uses the normal import/replacement path, so the old
/// package is kept for one-step undo. Nothing is uploaded and no page script runs.
/// </summary>
public sealed class ModUpdateService
{
    private readonly ModManager _manager;

    public ModUpdateService(ModManager manager) => _manager = manager;

    public async Task<LinkUpdate> CheckAsync(
        ModRecord mod,
        HttpClient? client = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(mod.SourceUrl))
        {
            return new LinkUpdate(mod.Id, mod.Name, "", LinkUpdateStatus.Unavailable,
                "No source link was saved with this package.");
        }

        var results = await LinkUpdateChecker
            .CheckAsync(new[] { mod }, client, cancellationToken)
            .ConfigureAwait(false);
        return results.FirstOrDefault()
            ?? new LinkUpdate(mod.Id, mod.Name, mod.SourceUrl, LinkUpdateStatus.Unavailable,
                "The source could not be checked.");
    }

    /// <summary>
    /// Downloads the saved source and replaces the package. The caller must have confirmed this
    /// already; the method never runs automatically. A Current check downloads nothing.
    /// </summary>
    public async Task<ModUpdateResult> UpdateAsync(
        ModRecord mod,
        string? targetDir,
        IProgress<FetchProgress>? progress = null,
        CancellationToken cancellationToken = default,
        Func<ModRecord, CancellationToken, Task<LinkUpdate>>? check = null,
        Func<string, string, CancellationToken, Task<FetchedPackage>>? download = null,
        HttpClient? client = null)
    {
        if (string.IsNullOrWhiteSpace(mod.SourceUrl))
        {
            throw new PackageException("This package has no saved source link to update from.");
        }

        LinkUpdate status = check is null
            ? await CheckAsync(mod, client, cancellationToken).ConfigureAwait(false)
            : await check(mod, cancellationToken).ConfigureAwait(false);

        if (status.Status == LinkUpdateStatus.Current)
        {
            return new ModUpdateResult(status, null, "The source reports no change.");
        }

        if (status.Status == LinkUpdateStatus.Unavailable)
        {
            return new ModUpdateResult(status, null, status.Detail);
        }

        string temporary = Path.Combine(
            Path.GetTempPath(),
            "vimm-update-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(temporary);
            FetchedPackage fetched = download is null
                ? await PackageFetcher
                    .DownloadAsync(mod.SourceUrl, temporary, progress, cancellationToken, client)
                    .ConfigureAwait(false)
                : await download(mod.SourceUrl, temporary, cancellationToken).ConfigureAwait(false);

            if (!File.Exists(fetched.Path))
            {
                throw new FileNotFoundException("The downloaded package is missing.", fetched.Path);
            }

            ModRecord updated = _manager.ReplacePackage(mod, fetched.Path, targetDir);
            return new ModUpdateResult(
                status,
                updated,
                $"Updated {mod.Name} to {updated.Name} {updated.Version}.");
        }
        finally
        {
            try
            {
                if (Directory.Exists(temporary))
                {
                    Directory.Delete(temporary, true);
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // A leftover temp folder is harmless.
            }
        }
    }
}
