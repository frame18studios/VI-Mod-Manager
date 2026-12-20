using System;
using System.IO;
using System.Net.Http;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using ViModManager.Core;

namespace ViModManager.Views;

public partial class MainWindow
{
    /// <summary>
    /// Explicit update check from the sidebar button: one HTTPS request, then a confirmed
    /// download that is verified before it can replace anything.
    /// </summary>
    private async Task CheckForAppUpdateAsync()
    {
        AppReleaseInfo? release;
        BeginBusy("Checking for updates…");
        try
        {
            release = await AppUpdate.FetchLatestAsync();
        }
        catch (Exception exception) when (
            exception is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
            await Dialogs.Info(this, "Update check failed",
                "Could not reach the releases feed: " + exception.Message);
            return;
        }
        finally
        {
            EndBusy();
        }

        if (release is null)
        {
            await Dialogs.Info(this, "Update check", "No published release was found.");
            return;
        }

        if (!AppUpdate.IsNewerVersion(AppInfo.Version, release.Version))
        {
            await Dialogs.Info(this, "Up to date",
                $"This build is {AppInfo.DisplayVersion}; the latest published release is {release.Tag}.");
            return;
        }

        bool download = await Dialogs.Confirm(this, "Update available",
            $"{release.Tag} is available"
            + (release.ExeSize > 0 ? $" ({PackageFetcher.FormatBytes(release.ExeSize)})" : "")
            + ".\n\nDownload and verify it now? The EXE is checked against the release SHA-256 before it can "
            + "replace this build, and the current EXE is kept as a rollback copy.",
            "Download");
        if (!download)
        {
            return;
        }

        string folder = Path.Combine(_services.DataDir, "updates", release.Version);
        string downloaded;
        BeginBusy("Downloading update…");
        _busyBar.IsIndeterminate = false;
        _busyBar.Value = 0;
        try
        {
            var progress = new Progress<long>(bytes =>
            {
                if (release.ExeSize > 0)
                {
                    _busyBar.Value = Math.Clamp(bytes * 100.0 / release.ExeSize, 0, 100);
                }

                _busyText.Text = "Downloading update… " + PackageFetcher.FormatBytes(bytes)
                    + (release.ExeSize > 0 ? " of " + PackageFetcher.FormatBytes(release.ExeSize) : "");
            });
            downloaded = await AppUpdate.DownloadAndVerifyAsync(release, folder, progress);
        }
        catch (Exception exception) when (
            exception is HttpRequestException or TaskCanceledException or IOException
                or UnauthorizedAccessException or InvalidOperationException or InvalidDataException)
        {
            await Dialogs.Info(this, "Update download failed", exception.Message);
            return;
        }
        finally
        {
            EndBusy();
        }

        await InstallDownloadedUpdateAsync(downloaded);
    }

    private async Task InstallDownloadedUpdateAsync(string path)
    {
        AppUpdateCandidate candidate;
        try
        {
            candidate = await Task.Run(() => AppUpdate.Inspect(path));
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or InvalidOperationException
                or FileNotFoundException)
        {
            await Dialogs.Info(this, "Update check failed", exception.Message);
            return;
        }

        if (!candidate.LooksLikeOurApp)
        {
            await Dialogs.Info(this, "Not a VI Mod Manager build",
                "The downloaded file does not identify itself as VI Mod Manager, so it was not installed.\n\n"
                + candidate.Detail);
            return;
        }

        string? current = Environment.ProcessPath;
        if (current is null)
        {
            await Dialogs.Info(this, "Update", "The running executable path is unknown.");
            return;
        }

        AppUpdateSwapPlan plan = AppUpdate.Plan(current, candidate.Path);
        if (!plan.CanApply)
        {
            await Dialogs.Info(this, "Cannot install this update", plan.Detail);
            return;
        }

        bool confirmed = await Dialogs.Confirm(this, "Install update",
            $"Replace this running build with {candidate.Version}?\n\n"
            + $"SHA-256\n{candidate.Sha256}\n\n"
            + $"The current EXE is kept as\n{plan.BackupExe}\nuntil the new build starts. "
            + "Settings, mods, profiles and backups live outside the EXE and are not touched. "
            + "The app restarts now.",
            "Install and restart", danger: true);
        if (!confirmed)
        {
            return;
        }

        try
        {
            await Task.Run(() => AppUpdate.Swap(plan));
            AppUpdate.StartAfterExit(Environment.ProcessId, plan.CurrentExe);
            if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            {
                desktop.Shutdown();
            }
            else
            {
                Close();
            }
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            await Dialogs.Info(this, "Update failed",
                exception.Message + "\n\nNothing was lost: the previous build is still at\n" + plan.BackupExe);
        }
    }
}
