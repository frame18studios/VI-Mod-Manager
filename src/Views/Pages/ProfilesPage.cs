using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using ViModManager.Core;
using ViModManager.Models;

namespace ViModManager.Views;

public partial class MainWindow
{
    private Control BuildProfilesPage()
    {
        var root = Ui.VStack(18);

        var (card, body) = SectionCard("Create snapshot");
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto") };
        _profileName = Ui.Field("Profile name (e.g. Default, Minimal, Testing)");
        row.Children.Add(_profileName);
        var save = Ui.BusyBtn("Save profile", SaveProfileAsync, "primary");
        save.Margin = new Thickness(10, 0, 6, 0);
        Grid.SetColumn(save, 1);
        row.Children.Add(save);
        var import = Ui.BusyBtn("Import .vmmpack", ImportModpackAsync, "soft");
        Grid.SetColumn(import, 2);
        row.Children.Add(import);
        body.Children.Add(row);
        body.Children.Add(Ui.Muted(
            "Modpacks share load order, variables and saved download links only — no package files or game assets.",
            true, 11));

        _profilesPanel = Ui.VStack(10);
        body.Children.Add(Ui.Rule(6, 4));
        body.Children.Add(_profilesPanel);
        root.Children.Add(card);

        return PageScroller(root);
    }

    private void RefreshProfiles()
    {
        Ui.Clear(_profilesPanel);
        var profiles = _viewModel.Profiles();
        if (profiles.Count == 0)
        {
            _profilesPanel.Children.Add(Ui.Muted("No saved profiles yet. Name your current setup above to create one.", true));
            RefreshSidebarProfile();
            return;
        }

        foreach (var profile in profiles)
        {
            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,Auto,Auto,Auto") };
            var marker = Ui.AccentMark();
            marker.VerticalAlignment = VerticalAlignment.Center;
            marker.Margin = new Thickness(0, 0, 14, 0);
            grid.Children.Add(marker);

            var info = Ui.VStack(4);
            Grid.SetColumn(info, 1);
            info.Children.Add(Ui.Text(profile.Name, null, false, 14, FontWeight.SemiBold));
            info.Children.Add(Ui.Muted(
                $"{profile.CreatedAt}  ·  {profile.Enabled.Count} package(s)  ·  {profile.Config.Sum(entry => entry.Value.Count)} value(s)",
                false, 11.5));
            grid.Children.Add(info);

            var apply = Ui.BusyBtn("Apply", () => ApplyProfileAsync(profile), "primary chip");
            apply.Margin = new Thickness(10, 0, 6, 0);
            Grid.SetColumn(apply, 2);
            grid.Children.Add(apply);

            var pack = Ui.BusyBtn("Export pack", () => ExportModpackAsync(profile), "soft chip");
            pack.Margin = new Thickness(0, 0, 6, 0);
            Grid.SetColumn(pack, 3);
            grid.Children.Add(pack);

            var rename = Ui.BusyBtn("Rename", () => RenameProfileAsync(profile), "ghost chip");
            rename.Margin = new Thickness(0, 0, 6, 0);
            Grid.SetColumn(rename, 4);
            grid.Children.Add(rename);

            var delete = Ui.BusyBtn("Delete", () => DeleteProfileAsync(profile), "danger chip");
            Grid.SetColumn(delete, 5);
            grid.Children.Add(delete);

            _profilesPanel.Children.Add(Ui.Panel(grid, "tight"));
        }

        RefreshSidebarProfile();
    }

    private void RefreshSidebarProfile()
    {
        var profile = _viewModel.Profiles().FirstOrDefault();
        _sideProfile.Text = profile is null ? "No profile saved" : $"Latest profile: {profile.Name}";
    }

    private async Task ExportModpackAsync(ModProfile profile)
    {
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Export a modpack",
            SuggestedFileName = SafePackName(profile.Name) + ModpackBundles.Extension,
            DefaultExtension = "vmmpack",
            FileTypeChoices = new[]
            {
                new FilePickerFileType("VI Mod Manager modpack")
                {
                    Patterns = new[] { "*.vmmpack" },
                },
            },
        });

        string? path = file?.TryGetLocalPath();
        if (path is null)
        {
            return;
        }

        try
        {
            ModpackDocument document = _viewModel.BuildModpack(profile.Name, profile);
            ModpackBundles.Write(path, document);
            int links = document.Entries.Count(entry => entry.SourceUrl.Length > 0);
            string warnings = document.Warnings.Count > 0
                ? "\n\n" + string.Join("\n", document.Warnings)
                : "";
            await Dialogs.Info(this, "Modpack exported",
                $"“{document.Name}” saved {document.Entries.Count} entry/entries and {links} download link(s)."
                + warnings);
        }
        catch (Exception exception)
        {
            await Dialogs.Info(this, "Could not export modpack", exception.Message);
        }
    }

    private async Task ImportModpackAsync()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Import a .vmmpack setup",
            AllowMultiple = false,
            FileTypeFilter = new[]
            {
                new FilePickerFileType("VI Mod Manager modpack") { Patterns = new[] { "*.vmmpack" } },
            },
        });

        string? path = files.Count == 0 ? null : files[0].TryGetLocalPath();
        if (path is null)
        {
            return;
        }

        ModpackDocument document;
        try
        {
            document = await Task.Run(() => ModpackBundles.Read(path));
        }
        catch (Exception exception)
        {
            await Dialogs.Info(this, "Could not read modpack", exception.Message);
            return;
        }

        bool confirmed = await Dialogs.Confirm(this, "Import modpack",
            $"“{document.Name}” lists {document.Entries.Count} mod(s). No assets are included.\n\n"
            + "Enabled states and saved settings will be applied to packages already in your library. "
            + "Missing packages with saved HTTPS links can be queued afterwards.",
            "Import");
        if (!confirmed)
        {
            return;
        }

        try
        {
            BeginBusy("Applying modpack…");
            ModpackApplyResult result = await Task.Run(() => _viewModel.ApplyModpack(document));
            RefreshAll();

            ModpackQueuePlan plan = ModpackQueue.Plan(result.Missing);
            var warnings = result.Warnings
                .Concat(plan.Warnings)
                .Distinct(StringComparer.Ordinal)
                .ToList();
            string warningText = warnings.Count > 0 ? "\n\n" + string.Join("\n", warnings) : "";

            if (result.Missing.Count == 0)
            {
                await Dialogs.Info(this, "Modpack applied",
                    $"{result.Applied} mod(s) matched your library and their saved settings were applied."
                    + warningText);
                return;
            }

            if (plan.Items.Count == 0)
            {
                string manual = plan.WithoutLinks.Count > 0
                    ? "\n\nNo saved HTTPS links were available for:\n"
                        + string.Join("\n", plan.WithoutLinks.Take(12))
                        + (plan.WithoutLinks.Count > 12
                            ? $"\n… and {plan.WithoutLinks.Count - 12} more"
                            : "")
                    : "";
                await Dialogs.Info(this, "Missing packages",
                    $"{result.Applied} of {document.Entries.Count} mod(s) matched your library; "
                    + $"{result.Missing.Count} still need their package files."
                    + manual
                    + "\n\nImport those package files manually, then apply the modpack again."
                    + warningText);
                return;
            }

            var reviewed = new ModpackQueuePlan(plan.Items, plan.WithoutLinks, warnings);
            string intro =
                $"{result.Applied} of {document.Entries.Count} mod(s) matched your library. "
                + $"{result.Missing.Count} still need their package files.\n\n"
                + "Only saved https:// links are queued. Nothing downloads until you confirm; "
                + "downloads can be stopped and resumed, and saved SHA-256 values are checked when present.";
            bool queueConfirmed = await Dialogs.ModpackQueue(this, "Missing packages", intro, reviewed);
            IReadOnlyList<ModpackQueueItem> queued = reviewed.AfterConfirmation(queueConfirmed);
            if (queued.Count == 0)
            {
                return;
            }

            var expectedSha256 = queued
                .Where(item => item.Sha256.Length == 64)
                .ToDictionary(item => item.Url, item => item.Sha256, StringComparer.OrdinalIgnoreCase);
            await ImportFromUrlAsync(
                string.Join(Environment.NewLine, queued.Select(item => item.Url)),
                startFetch: true,
                expectedSha256: expectedSha256);
        }
        catch (Exception exception)
        {
            await Dialogs.Info(this, "Could not apply modpack", exception.Message);
        }
        finally
        {
            EndBusy();
        }
    }

    private static string SafePackName(string name)
    {
        string cleaned = new string((name ?? "")
            .Where(character => !char.IsControl(character) && !Path.GetInvalidFileNameChars().Contains(character))
            .Take(80)
            .ToArray()).Trim();
        return cleaned.Length == 0 ? "modpack" : cleaned;
    }
}
