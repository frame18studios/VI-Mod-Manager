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
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        _profileName = Ui.Field("Profile name (e.g. Default, Minimal, Testing)");
        row.Children.Add(_profileName);
        var save = Ui.BusyBtn("Save profile", SaveProfileAsync, "primary");
        save.Margin = new Thickness(10, 0, 0, 0);
        Grid.SetColumn(save, 1);
        row.Children.Add(save);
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
            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,Auto,Auto,Auto,Auto") };
            var marker = Ui.AccentMark();
            marker.VerticalAlignment = VerticalAlignment.Center;
            marker.Margin = new Thickness(0, 0, 14, 0);
            grid.Children.Add(marker);

            var info = Ui.VStack(4);
            Grid.SetColumn(info, 1);
            var nameRow = Ui.HStack(8);
            nameRow.Children.Add(Ui.Text(profile.Name, null, false, 14, FontWeight.SemiBold));
            if (string.Equals(Settings.AppliedProfile, profile.Name, StringComparison.OrdinalIgnoreCase))
            {
                nameRow.Children.Add(Ui.Badge("Applied", "good"));
            }

            info.Children.Add(nameRow);
            info.Children.Add(Ui.Muted(
                $"{profile.CreatedAt}  ·  {profile.Enabled.Count} mod(s)  ·  {profile.Config.Sum(entry => entry.Value.Count)} value(s)",
                false, 11.5));
            grid.Children.Add(info);

            var switchTo = Ui.BusyBtn("Switch", () => SwitchProfileAsync(profile), "primary chip",
                "Apply this profile and deploy only what differs");
            switchTo.Margin = new Thickness(10, 0, 6, 0);
            Grid.SetColumn(switchTo, 2);
            grid.Children.Add(switchTo);

            var apply = Ui.BusyBtn("Values only", () => ApplyProfileAsync(profile), "soft chip",
                "Restore settings and enabled flags without changing the deployment");
            apply.Margin = new Thickness(0, 0, 6, 0);
            Grid.SetColumn(apply, 3);
            grid.Children.Add(apply);

            var pack = Ui.BusyBtn("Export pack", () => ExportModpackAsync(profile), "soft chip");
            pack.Margin = new Thickness(0, 0, 6, 0);
            Grid.SetColumn(pack, 4);
            grid.Children.Add(pack);

            var rename = Ui.BusyBtn("Rename", () => RenameProfileAsync(profile), "ghost chip");
            rename.Margin = new Thickness(0, 0, 6, 0);
            Grid.SetColumn(rename, 5);
            grid.Children.Add(rename);

            var delete = Ui.BusyBtn("Delete", () => DeleteProfileAsync(profile), "danger chip");
            Grid.SetColumn(delete, 6);
            grid.Children.Add(delete);

            _profilesPanel.Children.Add(Ui.Panel(grid, "tight"));
        }

        RefreshSidebarProfile();
    }

    private void RefreshSidebarProfile()
    {
        // The sidebar state card is owned by the shell; profile changes just ask it to re-read.
        RefreshShellState();
    }

    // ------------------------------------------------------------ collections
    private StackPanel _collectionsPanel = null!;

    private Control BuildCollectionsTab()
    {
        var root = Ui.VStack(18);

        var (importCard, importBody) = SectionCard("Offline collections",
            "A .vmmpack setup plus the package zips you already have");
        importBody.Children.Add(Ui.Muted(
            "Collections never download anything. Importing matches the collection against a folder "
            + "of package zips, verifies hashes where the collection pins them, then applies its load order "
            + "and settings. Importing a modpack alone applies saved settings to packages already in your library.",
            true, 11.5));
        var importRow = new WrapPanel();
        importRow.Children.Add(Spaced(Ui.BusyBtn("Import collection…", ImportOfflineCollectionAsync, "primary chip",
            "Choose a .vmmpack and the folder holding its package zips")));
        importRow.Children.Add(Spaced(Ui.BusyBtn("Import modpack…", ImportModpackAsync, "soft chip",
            "Apply a .vmmpack to packages already in the library")));
        importRow.Children.Add(Spaced(Ui.BusyBtn("Import MO2 modlist…", ImportMo2BridgeAsync, "ghost chip",
            "Convert a Mod Organizer 2 profile list into a collection")));
        importBody.Children.Add(importRow);
        root.Children.Add(importCard);

        var (exportCard, exportBody) = SectionCard("Export a profile as a collection",
            "Shares load order, variables and saved links only");
        _collectionsPanel = Ui.VStack(6);
        exportBody.Children.Add(_collectionsPanel);
        root.Children.Add(exportCard);

        return PageScroller(root);
    }

    private void RefreshCollections()
    {
        if (_collectionsPanel is null)
        {
            return;
        }

        Ui.Clear(_collectionsPanel);
        var profiles = _viewModel.Profiles();
        if (profiles.Count == 0)
        {
            _collectionsPanel.Children.Add(Ui.Muted(
                "No profiles yet. Save one on the Profiles tab, then export it here.", true, 11.5));
            return;
        }

        foreach (ModProfile profile in profiles.Take(20))
        {
            ModProfile captured = profile;
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
            var info = Ui.VStack(2);
            info.Children.Add(Ui.Text(profile.Name, null, false, 13, FontWeight.SemiBold));
            info.Children.Add(Ui.Muted(
                $"{profile.CreatedAt} · {profile.Enabled.Count} mod(s) · "
                + $"{profile.Config.Sum(entry => entry.Value.Count)} value(s)",
                false, 11));
            row.Children.Add(info);

            var export = Ui.BusyBtn("Export…", () => ExportModpackAsync(captured), "soft chip",
                "Write this profile as a .vmmpack file");
            export.Margin = new Thickness(10, 0, 0, 0);
            export.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(export, 1);
            row.Children.Add(export);

            _collectionsPanel.Children.Add(Ui.Panel(row, "tight"));
        }

        if (profiles.Count > 20)
        {
            _collectionsPanel.Children.Add(Ui.Muted($"+{profiles.Count - 20} more profile(s).", true, 11));
        }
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
            ModpackDocument document = await Task.Run(() =>
            {
                ModpackDocument built = _viewModel.BuildModpack(profile.Name, profile);
                ModpackBundles.Write(path, built);
                return built;
            });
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

    private async Task ImportOfflineCollectionAsync()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Choose a collection (.vmmpack)",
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

        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Folder containing the package zips",
            AllowMultiple = false,
        });
        string? folder = folders.Count == 0 ? null : folders[0].TryGetLocalPath();
        if (folder is null)
        {
            return;
        }

        ModpackDocument document;
        CollectionResolution resolution;
        try
        {
            document = await Task.Run(() => ModpackBundles.Read(path));
            resolution = await Task.Run(() => _viewModel.ResolveCollection(document, folder));
        }
        catch (Exception exception)
        {
            await Dialogs.Info(this, "Could not read collection", exception.Message);
            return;
        }

        if (resolution.PresentCount == 0)
        {
            await Dialogs.Info(this, "Nothing matched",
                $"{resolution.MissingCount} entr(ies) are missing and {resolution.MismatchCount} had a different hash. "
                + "Put the package zips in that folder and try again.");
            return;
        }

        string extra = resolution.ExtraFiles.Count > 0
            ? $" {resolution.ExtraFiles.Count} other zip(s) in the folder are not part of this collection."
            : "";
        var problems = resolution.Matches
            .Where(match => match.Status != "present")
            .Take(8)
            .Select(match => $"{match.Entry.Name} ({match.Status})")
            .ToList();
        string problemList = problems.Count > 0
            ? "\n\nNot imported: " + string.Join(", ", problems)
            : "";
        bool confirmed = await Dialogs.Confirm(this, "Offline collection",
            $"“{document.Name}” has {resolution.PresentCount} present package(s) in that folder, "
            + $"{resolution.MissingCount} missing and {resolution.MismatchCount} mismatched.{extra}{problemList}\n\n"
            + "Present packages are imported into your library, then the collection's load order and settings are applied. "
            + "Hash-pinned packages are verified; name-only matches are flagged in the result. Nothing is downloaded, "
            + "and files are not modified outside the library.",
            "Import present packages");
        if (!confirmed)
        {
            return;
        }

        try
        {
            BeginBusy("Importing offline collection…");
            CollectionInstallResult result = await Task.Run(() => _viewModel.InstallCollection(document, folder));
            RefreshAll();
            var lines = new List<string>
            {
                $"Imported {result.Imported} package(s); applied {result.Applied} entr(ies).",
            };
            if (result.Missing.Count > 0)
            {
                lines.Add("Still missing: " + string.Join(", ", result.Missing.Take(10)));
            }

            lines.AddRange(result.Warnings.Take(10));
            await Dialogs.Info(this, "Offline collection", string.Join("\n", lines));
        }
        catch (Exception exception)
        {
            await Dialogs.Info(this, "Could not import collection", exception.Message);
        }
        finally
        {
            EndBusy();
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

    private async Task ImportMo2BridgeAsync()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Choose a Mod Organizer 2 modlist.txt",
            AllowMultiple = false,
            FileTypeFilter = new[]
            {
                new FilePickerFileType("MO2 mod list") { Patterns = new[] { "modlist.txt", "*.txt" } },
                new FilePickerFileType("All files") { Patterns = new[] { "*" } },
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
            document = await Task.Run(() => ImportBridges.ReadMo2Profile(path));
        }
        catch (Exception exception)
        {
            await Dialogs.Info(this, "Could not read the MO2 list", exception.Message);
            return;
        }

        var save = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Save the imported collection",
            SuggestedFileName = "mo2-import" + ModpackBundles.Extension,
            DefaultExtension = "vmmpack",
            FileTypeChoices = new[]
            {
                new FilePickerFileType("VI Mod Manager modpack") { Patterns = new[] { "*.vmmpack" } },
            },
        });
        string? destination = save?.TryGetLocalPath();
        if (destination is null)
        {
            return;
        }

        try
        {
            await Task.Run(() => ModpackBundles.Write(destination, document));
        }
        catch (Exception exception)
        {
            await Dialogs.Info(this, "Could not write the collection", exception.Message);
            return;
        }

        bool apply = await Dialogs.Confirm(this, "MO2 list converted",
            $"Wrote {document.Entries.Count} entr(ies) to\n{destination}\n\n"
            + "Apply its enabled states and saved settings to matching mods now?",
            "Apply");
        if (!apply)
        {
            return;
        }

        try
        {
            BeginBusy("Applying the MO2 collection…");
            ModpackApplyResult result = await Task.Run(() => _viewModel.ApplyModpack(document));
            RefreshAll();
            await Dialogs.Info(this, "MO2 collection applied",
                $"{result.Applied} mod(s) matched your library."
                + (result.Missing.Count > 0
                    ? $"\n{result.Missing.Count} listed mod(s) are not in the library yet."
                    : ""));
        }
        catch (Exception exception)
        {
            await Dialogs.Info(this, "Could not apply the collection", exception.Message);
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
