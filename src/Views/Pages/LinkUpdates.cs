using System;
using System.Linq;
using System.Threading.Tasks;
using ViModManager.Core;

namespace ViModManager.Views;

public partial class MainWindow
{
    private async Task CheckUpdatesAsync()
    {
        if (!Settings.EnableUpdateChecks)
        {
            await Dialogs.Info(this, "Update checks are off",
                "Turn on “Allow source link checks” in Settings → Downloads & updates first. Nothing was sent.");
            return;
        }

        int count = _viewModel.Mods.Count(mod => !string.IsNullOrWhiteSpace(mod.SourceUrl));
        if (count == 0)
        {
            await Dialogs.Info(this, "No saved links",
                "Packages fetched from a link record their source. Import one from a URL to enable checks.");
            return;
        }

        bool confirmed = await Dialogs.Confirm(this, "Check for updates",
            $"Re-query {count} saved source link(s)?\n\n"
            + "Only public HTTPS headers are read. The app will not download files, log in, solve CAPTCHAs or bypass paywalls. "
            + "A changed header is a possible update, not a confirmed version.",
            "Check");
        if (!confirmed)
        {
            return;
        }

        BeginBusy("Checking saved links…");
        try
        {
            var results = await Task.Run(() => LinkUpdateChecker.CheckAsync(_viewModel.Mods.ToList()));
            int possible = results.Count(result => result.Status == LinkUpdateStatus.PossibleUpdate);
            _possibleUpdates = results
                .Where(result => result.Status == LinkUpdateStatus.PossibleUpdate)
                .Select(result => result.Name)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (_modCards is not null)
            {
                RefreshLibrary();
            }

            var lines = results.Select(result =>
                $"{Label(result.Status)} · {result.Name}\n  {result.Detail}").Take(20);
            string body = string.Join("\n\n", lines);
            if (results.Count > 20)
            {
                body += $"\n\n… and {results.Count - 20} more link(s).";
            }

            await Dialogs.Info(this, "Update check",
                $"{possible} possible update(s) out of {results.Count} checked.\n\n" + body
                + (possible > 0
                    ? "\n\nOpen a mod in the Library and use its Dependencies tab to update it."
                    : ""));

            if (possible > 0)
            {
                bool update = await Dialogs.Confirm(this, "Updates available",
                    $"{possible} mod(s) may have an update. Download and replace them now?\n\n"
                    + "The check only saw changed headers; each download is verified before it replaces anything.",
                    "Update now");
                if (update)
                {
                    await UpdatePossiblyUpdatedAsync();
                }
            }
        }
        catch (Exception exception)
        {
            await Dialogs.Info(this, "Update check failed", exception.Message);
        }
        finally
        {
            EndBusy();
        }
    }

    private static string Label(LinkUpdateStatus status) => status switch
    {
        LinkUpdateStatus.PossibleUpdate => "Possible update",
        LinkUpdateStatus.Current => "No change",
        LinkUpdateStatus.Unknown => "Unknown",
        _ => "Unavailable",
    };
}
