using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Automation;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using ViModManager.Core;
using ViModManager.Models;

namespace ViModManager.Views;

public partial class MainWindow
{
    private sealed class StudioFileRow
    {
        public required string Source { get; init; }
        public required TextBox Destination { get; init; }
        public required Border Row { get; init; }
    }

    // ------------------------------------------------------------ add-mods hub

    private async Task ShowAddModsAsync()
    {
        Func<Task>? chosen = null;
        Window dialog = CreateStudioWindow("Add mods", 620, out StackPanel body);

        var grid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,*"),
            RowDefinitions = new RowDefinitions("Auto,Auto"),
        };

        void Place(Control card, int column, int row)
        {
            card.Margin = new Thickness(
                column == 0 ? 0 : 5,
                row == 0 ? 0 : 5,
                column == 1 ? 0 : 5,
                row == 1 ? 0 : 5);
            Grid.SetColumn(card, column);
            Grid.SetRow(card, row);
            grid.Children.Add(card);
        }

        Place(OptionCard(Icons.Import, "Import files", "A .zip, a folder or a single file.",
            () =>
            {
                chosen = ImportAsync;
                dialog.Close();
            }), 0, 0);
        Place(OptionCard(Icons.Link, "From a link", "Paste a mod page or a direct .zip link.",
            () =>
            {
                chosen = ImportFromUrlAsync;
                dialog.Close();
            }), 1, 0);
        Place(OptionCard(Icons.Build, "Create a mod", "Bundle your own files.",
            () =>
            {
                chosen = CreateModAsync;
                dialog.Close();
            }), 0, 1);
        Place(OptionCard(Icons.Assets, "Browse assets", "Replace one file inside a mod.",
            () =>
            {
                chosen = () =>
                {
                    GoTab(Pages.Library, Tabs.LibraryFiles);
                    return Task.CompletedTask;
                };
                dialog.Close();
            }), 1, 1);

        body.Children.Add(grid);

        var footer = Ui.HStack(0);
        footer.HorizontalAlignment = HorizontalAlignment.Right;
        footer.Children.Add(Ui.Btn("Cancel", dialog.Close, "ghost"));
        body.Children.Add(footer);

        await dialog.ShowDialog(this);
        if (chosen is not null)
        {
            await chosen();
        }
    }

    private static Border OptionCard(string icon, string title, string detail, Action pick)
    {
        var content = Ui.VStack(6);
        content.Children.Add(Icons.Vector(icon, 19, Ui.Brush("AccentBrush")));
        content.Children.Add(Ui.Text(title, "h2", true));
        content.Children.Add(Ui.Muted(detail, true, 11));

        var card = new Border
        {
            Child = content,
            Padding = new Thickness(15, 13),
            Cursor = new Cursor(StandardCursorType.Hand),
        };
        card.Classes.Add("preset-card");
        card.Focusable = true;
        AutomationProperties.SetName(card, $"{title}. {detail}");
        AutomationProperties.SetHelpText(card, "Enter picks this option.");
        card.PointerPressed += (_, _) => pick();
        card.KeyDown += (_, args) =>
        {
            if (args.Key is Key.Enter or Key.Space)
            {
                args.Handled = true;
                pick();
            }
        };
        return card;
    }

    // ------------------------------------------------------------ browser links

    private void SetupProtocolLinks()
    {
        string directory = UriProtocol.RequestDirectory();
        if (Directory.Exists(directory))
        {
            _protocolWatcher = new FileSystemWatcher(directory, "vimm-link-*.txt")
            {
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite,
                EnableRaisingEvents = true,
            };
            _protocolWatcher.Created += (_, _) => Dispatcher.UIThread.Post(ProcessQueuedProtocolLinks);
            _protocolWatcher.Changed += (_, _) => Dispatcher.UIThread.Post(ProcessQueuedProtocolLinks);
            Closed += (_, _) => _protocolWatcher.Dispose();
        }

        // A link can be waiting from this launch, or arrive while the window is still opening.
        // Queue it now but only show the importer once the window can host a dialog.
        Opened += (_, _) =>
        {
            _windowReady = true;
            ProcessQueuedProtocolLinks();
        };
    }

    private void ProcessQueuedProtocolLinks()
    {
        foreach (string link in UriProtocol.TakePending())
        {
            _protocolLinks.Enqueue(link);
        }

        if (_windowReady)
        {
            _ = DrainProtocolLinksAsync();
        }
    }

    private async Task DrainProtocolLinksAsync()
    {
        if (_protocolImportRunning)
        {
            return;
        }

        _protocolImportRunning = true;
        try
        {
            while (_protocolLinks.Count > 0)
            {
                string link = _protocolLinks.Dequeue();
                try
                {
                    await ImportFromUrlAsync(link);
                }
                catch (Exception exception)
                {
                    await Dialogs.Info(this, "Browser link", exception.Message);
                }
            }
        }
        finally
        {
            _protocolImportRunning = false;
        }
    }

    // ------------------------------------------------------------ url import

    private Task ImportFromUrlAsync() => ImportFromUrlAsync(null);

    private long EffectiveDownloadLimitBytes() =>
        Settings.AutoDownloadLimit
            ? PackageFetcher.AutoLimitBytes()
            : Math.Clamp(Settings.MaxDownloadMb, AppSettings.MinDownloadMb, AppSettings.MaxDownloadMbLimit)
                * 1024L * 1024L;

    private async Task ImportFromUrlAsync(
        string? initialUrl,
        bool startFetch = false,
        IReadOnlyDictionary<string, string>? expectedSha256 = null)
    {
        Window dialog = CreateStudioWindow("Import from a link", 660, out StackPanel body);
        body.Children.Add(Ui.Muted(
            "Paste one mod page or direct file link per line — .zip, .rar, .7z, .json, anything. "
            + "Links are fetched in order and imported together after review.", true, 11.5));

        var url = new TextBox
        {
            Watermark = "https://example.com/mod-page\nhttps://example.com/files/mod.zip",
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            Height = 64,
            Text = initialUrl ?? "",
        };
        body.Children.Add(url);

        body.Children.Add(Ui.Muted(
            $"Limit {PackageFetcher.FormatBytes(EffectiveDownloadLimitBytes())} · changed in Settings",
            false, 10.5));

        var recentLinks = Settings.RecentLinks.Take(4).ToList();
        if (recentLinks.Count > 0)
        {
            var recentRow = new WrapPanel();
            recentRow.Children.Add(Ui.Overline("RECENT"));
            foreach (string link in recentLinks)
            {
                string captured = link;
                var chip = Ui.Btn(HostLabel(link), () => AddLink(captured), "ghost chip", link);
                chip.Margin = new Thickness(8, 0, 6, 4);
                recentRow.Children.Add(chip);
            }

            body.Children.Add(recentRow);
        }

        var progress = new ProgressBar
        {
            Minimum = 0,
            Maximum = 100,
            Height = 5,
            IsVisible = false,
        };
        body.Children.Add(progress);

        var status = Ui.Muted("", true, 11.5);
        status.IsVisible = false;
        body.Children.Add(status);

        var candidatesPanel = new WrapPanel();
        body.Children.Add(candidatesPanel);

        var queueLabel = Ui.Muted("", true, 11.5);
        queueLabel.IsVisible = false;
        body.Children.Add(queueLabel);

        var previewPanel = Ui.VStack(7);
        var previewName = Ui.Text("", "h2", true);
        var previewMeta = Ui.Muted("", true, 11.5);
        var previewBadges = Ui.HStack(0);
        var previewFiles = Ui.Muted("", true, 11.5);
        var previewVars = Ui.Muted("", true, 11);
        var previewConfig = Ui.Mono("", true);
        previewConfig.IsVisible = false;
        var previewPaths = Ui.Mono("", true);
        var previewHash = Ui.Mono("", true);
        previewPanel.Children.Add(previewName);
        previewPanel.Children.Add(previewMeta);
        previewPanel.Children.Add(previewBadges);
        previewPanel.Children.Add(previewFiles);
        previewPanel.Children.Add(previewVars);
        previewPanel.Children.Add(previewConfig);
        previewPanel.Children.Add(previewPaths);
        previewPanel.Children.Add(previewHash);
        var preview = Ui.Inset(previewPanel, new Thickness(14));
        preview.IsVisible = false;
        body.Children.Add(preview);

        var error = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            Foreground = Ui.Brush("DangerBrush"),
            IsVisible = false,
        };
        Ui.BindTextTokens(error, 12);
        body.Children.Add(error);

        var queue = new List<FetchedPackage>();
        ModRecord? imported = null;
        CancellationTokenSource? downloadCts = null;
        bool busy = false;

        var fetch = new Button { Content = "Fetch & inspect" };
        fetch.Classes.Add("soft");
        var accept = new Button { Content = "Import package", IsEnabled = false };
        accept.Classes.Add("primary");

        void ShowError(string message)
        {
            error.Text = message;
            error.IsVisible = true;
        }

        // Chips add to the queue instead of replacing it, so several links can be staged at once.
        void AddLink(string link)
        {
            string current = url.Text ?? "";
            url.Text = current.TrimEnd().Length == 0
                ? link
                : current.TrimEnd() + Environment.NewLine + link;
        }

        void ShowCandidates(IReadOnlyList<string> candidates)
        {
            candidatesPanel.Children.Clear();
            foreach (string candidate in candidates.Take(8))
            {
                string captured = candidate;
                var chip = Ui.Btn(ShortLink(candidate), () =>
                {
                    url.Text = captured;
                    Ui.RunGuarded(dialog, "Fetch", FetchAsync);
                }, "ghost chip", candidate);
                chip.Margin = new Thickness(0, 0, 6, 4);
                candidatesPanel.Children.Add(chip);
            }
        }

        void ShowPreview(FetchedPackage result)
        {
            JsonObject? manifest = result.Contents.Manifest;
            var schema = ModConfig.ParseSchema(manifest?["settings"] ?? manifest?["variables"]);
            var files = manifest is null ? new List<PackageFile>() : Packages.Files(manifest);

            previewName.Text = ReadText(manifest?["name"])
                ?? (result.Note == "single file" ? result.SuggestedName : Path.GetFileNameWithoutExtension(result.SuggestedName));
            previewMeta.Text = $"{ReadText(manifest?["version"]) ?? "Unknown version"} · {ReadText(manifest?["author"]) ?? "Unknown author"}";
            previewBadges.Children.Clear();
            previewBadges.Children.Add(Ui.Badge(
                ModClassifier.Classify(manifest, files.Select(file => file.Destination)), "accent"));
            previewBadges.Children.Add(Ui.Badge(files.Count == 1 ? "1 file" : $"{files.Count} files"));
            previewBadges.Children.Add(Ui.Badge(schema.Count == 1 ? "1 variable" : $"{schema.Count} variables"));

            var groups = files
                .GroupBy(file => ModClassifier.Classify(new[] { file.Destination }))
                .Select(group => $"{group.Key} × {group.Count()}")
                .ToList();
            previewFiles.Text = groups.Count > 0
                ? string.Join("  ·  ", groups)
                : result.Note == "single file"
                    ? $"Single file · {result.SuggestedName}"
                    : $"{result.Contents.Entries.Count} archive entries, no manifest";

            previewVars.Text = schema.Count == 0
                ? "No editable variables."
                : "Variables: " + string.Join(" · ", schema.Take(8).Select(field => field.Label));

            string? config = ModConfig.ConfigDestination(manifest);
            previewConfig.Text = config is null ? "" : "config → " + config;
            previewConfig.IsVisible = config is not null;

            previewPaths.Text = files.Count == 0
                ? ""
                : "Deploys:\n" + string.Join("\n", files.Take(6).Select(file => "  → " + file.Destination))
                    + (files.Count > 6 ? $"\n  … and {files.Count - 6} more" : "");
            previewPaths.IsVisible = files.Count > 0;

            previewHash.Text = $"sha256 {result.Sha256[..16]}…  ·  {PackageFetcher.FormatBytes(result.Bytes)}  ·  {result.FinalUri.Host}";
            preview.IsVisible = true;
        }

        var cancel = new Button { Content = "Cancel" };
        cancel.Classes.Add("ghost");
        cancel.Click += (_, _) =>
        {
            if (busy)
            {
                downloadCts?.Cancel();
                return;
            }

            dialog.Close();
        };

        async Task FetchAsync()
        {
            if (busy)
            {
                return;
            }

            error.IsVisible = false;
            candidatesPanel.Children.Clear();
            queueLabel.IsVisible = false;
            preview.IsVisible = false;
            accept.IsEnabled = false;
            queue.Clear();

            var (parsedLinks, linkErrors) = PackageFetcher.ParseLinks(url.Text);
            IReadOnlyList<Uri> targets = parsedLinks;
            var failures = new List<string>(linkErrors);

            if (targets.Count == 0)
            {
                ShowError(failures.Count > 0
                    ? string.Join("\n", failures)
                    : "Enter at least one mod page or direct file link.");
                return;
            }

            busy = true;
            fetch.IsEnabled = false;
            cancel.Content = "Stop";
            downloadCts?.Dispose();
            downloadCts = new CancellationTokenSource();

            progress.IsVisible = true;
            progress.IsIndeterminate = true;
            status.IsVisible = true;

            try
            {
                for (int index = 0; index < targets.Count; index++)
                {
                    CancellationToken token = downloadCts.Token;
                    token.ThrowIfCancellationRequested();
                    Uri targetUri = targets[index];
                    status.Text = $"Fetching {index + 1} of {targets.Count} · {targetUri.Host}…";

                    PageProbe probe = await PackageFetcher.ProbeAsync(targetUri.ToString(), token);
                    if (probe.Download is null)
                    {
                        failures.Add($"{ShortLink(targetUri.ToString())}: "
                            + (probe.Note ?? "No download link was found on that page."));
                        ShowCandidates(probe.Candidates);
                        continue;
                    }

                    // A release page can publish several builds (and an index several releases):
                    // never guess silently - list them and let the user pick.
                    if (targetUri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase)
                        && targetUri.AbsolutePath.Contains("/releases", StringComparison.OrdinalIgnoreCase)
                        && probe.Candidates.Count > 1)
                    {
                        status.IsVisible = true;
                        status.Text = $"{probe.Candidates.Count} files or versions found - choose one below.";
                        progress.IsVisible = false;
                        ShowCandidates(probe.Candidates);
                        continue;
                    }

                    Uri download = probe.Download;
                    status.Text = string.Equals(download.AbsoluteUri, probe.Page.AbsoluteUri, StringComparison.OrdinalIgnoreCase)
                        ? $"Downloading {index + 1} of {targets.Count} · {download.Host}…"
                        : $"Found a download link for {index + 1} of {targets.Count} on {probe.Page.Host}…";

                    // A stable folder per source keeps .part and JSON sidecars between runs, so a
                    // cancelled or interrupted download resumes when the same link is pasted again.
                    string directory = PackageFetcher.DownloadFolderFor(targetUri.ToString());
                    var reporter = new Progress<FetchProgress>(value =>
                    {
                        progress.IsIndeterminate = false;
                        string amount = value.Total is long total && total > 0
                            ? $"{PackageFetcher.FormatBytes(value.Bytes)} of {PackageFetcher.FormatBytes(total)}"
                            : PackageFetcher.FormatBytes(value.Bytes) + " downloaded";
                        status.Text = $"[{index + 1}/{targets.Count}] {amount}";
                        if (value.Total is long reportedTotal && reportedTotal > 0)
                        {
                            progress.Value = Math.Clamp(value.Bytes * 100d / reportedTotal, 0, 100);
                        }
                    });

                    FetchedPackage result = await PackageFetcher.DownloadAsync(
                        download.ToString(),
                        directory,
                        reporter,
                        cancellationToken: token,
                        maxBytes: EffectiveDownloadLimitBytes());

                    if (expectedSha256 is not null
                        && expectedSha256.TryGetValue(targetUri.ToString(), out string? expected)
                        && expected.Length > 0
                        && !string.Equals(expected, result.Sha256, StringComparison.OrdinalIgnoreCase))
                    {
                        failures.Add($"{ShortLink(targetUri.ToString())}: SHA-256 does not match the modpack "
                            + $"({ShortHash(result.Sha256)} expected {ShortHash(expected)}). The file was not queued.");
                        TryDeleteFetched(result.Path);
                        continue;
                    }

                    queue.Add(result);
                    RememberLink(download.ToString());
                    ShowPreview(result);
                    queueLabel.Text = queue.Count == 1
                        ? "1 package ready · interrupted downloads resume from their .part file."
                        : $"{queue.Count} packages ready · interrupted downloads resume from their .part files.";
                    queueLabel.IsVisible = true;
                }

                progress.IsVisible = false;
                if (queue.Count > 0)
                {
                    accept.IsEnabled = true;
                    status.Text = $"Ready · {queue.Count} package(s) · "
                        + PackageFetcher.FormatBytes(queue.Sum(item => item.Bytes));
                }
                else
                {
                    status.IsVisible = candidatesPanel.Children.Count > 0;
                }

                if (failures.Count > 0)
                {
                    ShowError("Some links were skipped:\n" + string.Join("\n", failures.Take(8)));
                }
            }
            catch (OperationCanceledException)
            {
                progress.IsVisible = false;
                status.IsVisible = false;
                ShowError("Download stopped. Resumable parts were kept; paste the same link to continue.");
            }
            catch (Exception exception)
            {
                progress.IsVisible = false;
                status.IsVisible = false;
                ShowError(exception.Message);
            }
            finally
            {
                busy = false;
                fetch.IsEnabled = true;
                cancel.Content = "Cancel";
            }
        }

        fetch.Click += async (_, _) => await FetchAsync();

        accept.Click += async (_, _) =>
        {
            if (queue.Count == 0 || !accept.IsEnabled || busy)
            {
                return;
            }

            error.IsVisible = false;
            busy = true;
            accept.IsEnabled = false;
            fetch.IsEnabled = false;
            cancel.IsEnabled = false;
            status.IsVisible = true;
            status.Text = $"Importing {queue.Count} package(s)…";
            try
            {
                foreach (FetchedPackage item in queue.ToList())
                {
                    status.Text = $"Importing {item.SuggestedName}…";
                    var (record, _) = await Task.Run(() => _viewModel.ImportAsync(item.Path, PackageSource.From(item)));
                    imported = record;
                    queue.Remove(item);
                    TryDeleteFetched(item.Path);
                }

                dialog.Close();
            }
            catch (Exception exception)
            {
                status.IsVisible = false;
                accept.IsEnabled = queue.Count > 0;
                fetch.IsEnabled = true;
                ShowError(exception.Message);
            }
            finally
            {
                busy = false;
                cancel.IsEnabled = true;
            }
        };

        var buttons = Ui.HStack(10);
        buttons.HorizontalAlignment = HorizontalAlignment.Right;
        buttons.Children.Add(cancel);
        buttons.Children.Add(fetch);
        buttons.Children.Add(accept);
        body.Children.Add(buttons);

        dialog.Closed += (_, _) => downloadCts?.Cancel();

        if (startFetch)
        {
            dialog.Opened += (_, _) =>
                Dispatcher.UIThread.Post(() => Ui.RunGuarded(dialog, "Fetch", FetchAsync));
        }

        try
        {
            await dialog.ShowDialog(this);
        }
        finally
        {
            downloadCts?.Cancel();
            downloadCts?.Dispose();

            // Final, already-fetched files are disposable; .part sidecars stay for a later resume.
            foreach (FetchedPackage item in queue)
            {
                TryDeleteFetched(item.Path);
            }
        }

        if (imported is not null && !Settings.OpenAfterFetch)
        {
            RefreshAll();
            return;
        }

        SelectImported(imported);
    }

    // ------------------------------------------------------------ mod maker

    private async Task CreateModAsync()
    {
        Window dialog = CreateStudioWindow("Create a mod", 760, out StackPanel body);
        body.Children.Add(Ui.Muted("Add files and set where each one deploys.", true, 11.5));

        var convertButton = new Button { Content = "Convert a FOMOD package…" };
        convertButton.Classes.Add("soft");
        var convertRow = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
        convertRow.Children.Add(convertButton);
        var convertHint = Ui.Muted(
            "Uses only the declared file mappings in fomod/ModuleConfig.xml; installer scripts are never run.",
            true, 11);
        convertHint.Margin = new Thickness(9, 0, 0, 0);
        convertHint.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(convertHint, 1);
        convertRow.Children.Add(convertHint);
        body.Children.Add(convertRow);

        var name = Ui.Field("Mod name");
        body.Children.Add(Labeled("NAME", name));

        var version = Ui.Field("Version", "1.0.0");
        var defaultAuthor = Settings.DefaultAuthor.Trim();
        var author = Ui.Field("Author", defaultAuthor.Length > 0 ? defaultAuthor : Environment.UserName);
        var meta = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*") };
        var versionBlock = Labeled("VERSION", version);
        versionBlock.Margin = new Thickness(0, 0, 5, 0);
        var authorBlock = Labeled("AUTHOR", author);
        authorBlock.Margin = new Thickness(5, 0, 0, 0);
        meta.Children.Add(versionBlock);
        Grid.SetColumn(authorBlock, 1);
        meta.Children.Add(authorBlock);
        body.Children.Add(meta);

        var description = new TextBox
        {
            Watermark = "What does this change?",
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            Height = 62,
        };
        body.Children.Add(Labeled("DESCRIPTION", description));

        var rows = new List<StudioFileRow>();
        var filesPanel = Ui.VStack(6);
        var empty = Ui.Muted("No files yet.");
        filesPanel.Children.Add(empty);

        var filesTitle = Ui.H2("Files");
        var addFiles = new Button { Content = "Add files…" };
        addFiles.Classes.Add("soft");
        var filesHeader = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        filesHeader.Children.Add(filesTitle);
        Grid.SetColumn(addFiles, 1);
        filesHeader.Children.Add(addFiles);
        body.Children.Add(filesHeader);

        var totalLabel = Ui.Muted("", false, 11);
        body.Children.Add(totalLabel);

        var filesBox = Ui.Inset(filesPanel, new Thickness(10));
        filesBox.MinHeight = 54;
        body.Children.Add(new ScrollViewer { Content = filesBox, MaxHeight = 230 });

        var config = Ui.Field("Optional, e.g. mods/neon-nights/settings.json");
        body.Children.Add(Labeled("OPTIONAL CONFIG TARGET", config));

        var lint = Ui.Muted("", true, 11.5);
        body.Children.Add(lint);
        name.TextChanged += (_, _) => RefreshLint();
        config.TextChanged += (_, _) => RefreshLint();

        var buildProgress = new ProgressBar
        {
            Minimum = 0,
            Maximum = 100,
            Height = 5,
            IsVisible = false,
        };
        body.Children.Add(buildProgress);

        var error = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            Foreground = Ui.Brush("DangerBrush"),
            IsVisible = false,
        };
        Ui.BindTextTokens(error, 12);
        body.Children.Add(error);

        var status = Ui.Muted("", true, 11.5);
        status.IsVisible = false;
        body.Children.Add(status);

        ModRecord? imported = null;
        string? conversionSummary = null;
        CancellationTokenSource? buildCts = null;
        bool building = false;

        var build = new Button { Content = "Build & import" };
        build.Classes.Add("primary");
        var cancel = new Button { Content = "Cancel" };
        cancel.Classes.Add("ghost");
        cancel.Click += (_, _) =>
        {
            if (building)
            {
                buildCts?.Cancel();
                return;
            }

            dialog.Close();
        };

        var buttons = Ui.HStack(10);
        buttons.HorizontalAlignment = HorizontalAlignment.Right;
        buttons.Children.Add(cancel);
        buttons.Children.Add(build);
        body.Children.Add(buttons);

        void ShowError(string message)
        {
            error.Text = message;
            error.IsVisible = true;
            status.IsVisible = false;
        }

        void RefreshLint()
        {
            var fileArray = new JsonArray();
            for (int index = 0; index < rows.Count; index++)
            {
                fileArray.Add(new JsonObject
                {
                    ["source"] = $"payload/{index + 1:D2}-{Path.GetFileName(rows[index].Source)}",
                    ["destination"] = rows[index].Destination.Text ?? "",
                });
            }

            var preview = new JsonObject
            {
                ["id"] = ModBuilder.SuggestId(name.Text ?? ""),
                ["name"] = name.Text ?? "",
                ["files"] = fileArray,
            };
            if (!string.IsNullOrWhiteSpace(config.Text))
            {
                preview["config"] = new JsonObject { ["file"] = config.Text };
            }

            var issues = ManifestLinter.Lint(preview);
            lint.Foreground = Ui.Brush(ManifestLinter.HasErrors(issues) ? "WarnBrush" : "MutedBrush");
            lint.Text = issues.Count == 0
                ? "Manifest check: clean."
                : "Manifest check:\n" + string.Join("\n", issues.Take(8)
                    .Select(issue => $"  {issue.Severity}: {issue.Message}"));
        }

        void UpdateTotal()
        {
            long total = 0;
            foreach (var row in rows)
            {
                try
                {
                    total += new FileInfo(row.Source).Length;
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    // A vanished file is reported when the build runs.
                }
            }

            filesTitle.Text = rows.Count == 0 ? "Files" : $"Files · {rows.Count}";
            totalLabel.Text = rows.Count == 0 ? "" : $"Total {PackageFetcher.FormatBytes(total)}";
            totalLabel.Foreground = Ui.Brush(total > 1024L * 1024 * 1024 ? "WarnBrush" : "MutedBrush");
            RefreshLint();
        }

        void AddRow(string path)
        {
            if (rows.Any(row => string.Equals(row.Source, path, StringComparison.OrdinalIgnoreCase)))
            {
                return;
            }

            string destinationHint = $"mods/{ModBuilder.SuggestId(name.Text ?? "")}/{Path.GetFileName(path)}";
            var destination = Ui.Field("path inside the target folder", destinationHint);
            destination.TextChanged += (_, _) => RefreshLint();

            long length = 0;
            try
            {
                length = new FileInfo(path).Length;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // Reported at build time.
            }

            var labels = Ui.VStack(1);
            labels.Children.Add(Ui.Text(Path.GetFileName(path), null, false, 12.5, FontWeight.SemiBold));
            var meta2 = Ui.HStack(6);
            meta2.Children.Add(Ui.Muted(PackageFetcher.FormatBytes(length), false, 10.5));
            if (length >= 1024L * 1024 * 512)
            {
                meta2.Children.Add(Ui.Badge("large", "warn"));
            }

            labels.Children.Add(meta2);

            var remove = new Button { Content = "✕", Width = 28, Height = 28, MinHeight = 28, Padding = new Thickness(0) };
            remove.Classes.Add("icon");

            var top = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
            top.Children.Add(labels);
            Grid.SetColumn(remove, 1);
            top.Children.Add(remove);

            var content = Ui.VStack(5);
            content.Children.Add(top);
            content.Children.Add(destination);
            string extension = Path.GetExtension(path).ToLowerInvariant();
            if (extension is ".rpf" or ".pak")
            {
                content.Children.Add(Ui.Muted(
                    "Whole file — its contents can't be read or edited here.", true, 10.5));
            }

            var border = Ui.Inset(content, new Thickness(10));

            var row = new StudioFileRow { Source = path, Destination = destination, Row = border };
            remove.Click += (_, _) =>
            {
                rows.Remove(row);
                filesPanel.Children.Remove(border);
                if (rows.Count == 0 && !filesPanel.Children.Contains(empty))
                {
                    filesPanel.Children.Add(empty);
                }

                UpdateTotal();
            };

            rows.Add(row);
            filesPanel.Children.Remove(empty);
            filesPanel.Children.Add(border);
            UpdateTotal();
        }

        addFiles.Click += async (_, _) =>
        {
            if (building)
            {
                return;
            }

            try
            {
                var picked = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
                {
                    Title = "Add files to your mod",
                    AllowMultiple = true,
                });

                foreach (var item in picked)
                {
                    string? path = item.TryGetLocalPath();
                    if (!string.IsNullOrEmpty(path) && File.Exists(path))
                    {
                        AddRow(path);
                    }
                }
            }
            catch (Exception exception)
            {
                ShowError(exception.Message);
            }
        };

        convertButton.Click += async (_, _) =>
        {
            if (building)
            {
                return;
            }

            try
            {
                var picked = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
                {
                    Title = "Choose a FOMOD package",
                    AllowMultiple = false,
                    FileTypeFilter = new[]
                    {
                        new FilePickerFileType("ZIP packages") { Patterns = new[] { "*.zip" } },
                        new FilePickerFileType("All files") { Patterns = new[] { "*" } },
                    },
                });

                string? source = picked.Count > 0 ? picked[0].TryGetLocalPath() : null;
                if (string.IsNullOrEmpty(source) || !File.Exists(source))
                {
                    return;
                }

                error.IsVisible = false;
                building = true;
                build.IsEnabled = false;
                addFiles.IsEnabled = false;
                convertButton.IsEnabled = false;
                cancel.Content = "Cancel conversion";
                status.IsVisible = true;
                status.Text = "Reading fomod/ModuleConfig.xml…";
                buildProgress.IsVisible = true;
                buildProgress.Value = 0;

                string temporary = Path.Combine(
                    Path.GetTempPath(), "vimm-fomod-" + Guid.NewGuid().ToString("N"));
                buildCts?.Dispose();
                buildCts = new CancellationTokenSource();
                CancellationToken convertToken = buildCts.Token;
                try
                {
                    Directory.CreateDirectory(temporary);
                    string stem = Path.GetFileNameWithoutExtension(source);
                    if (stem.Length == 0)
                    {
                        stem = "fomod-package";
                    }

                    string output = Path.Combine(temporary, stem + "-vmm.zip");
                    var reporter = new Progress<FomodConvertProgress>(value =>
                    {
                        double percent = value.BytesTotal <= 0
                            ? 0
                            : Math.Clamp(value.BytesDone * 100d / value.BytesTotal, 0, 100);
                        buildProgress.Value = percent;
                        status.Text = $"Converting {Path.GetFileName(value.Entry)} · "
                            + $"{value.Index}/{value.Total} · "
                            + $"{PackageFetcher.FormatBytes(value.BytesDone)} of "
                            + PackageFetcher.FormatBytes(value.BytesTotal);
                    });

                    // Copying a multi-gigabyte package must never run on the UI thread.
                    FomodConvertResult result = await Task.Run(
                        () => FomodConverter.Convert(source, output, reporter, convertToken),
                        convertToken);

                    status.Text = "Importing converted package…";
                    buildProgress.IsIndeterminate = true;
                    var (record, _) = await Task.Run(() => _viewModel.ImportAsync(result.PackagePath));
                    imported = record;
                    conversionSummary = $"“{result.Name}” converted with {result.FileCount} file(s) "
                        + $"and {result.GroupCount} option(s).";
                    if (result.Notes.Count > 0)
                    {
                        conversionSummary += "\n\n" + string.Join("\n", result.Notes);
                    }

                    dialog.Close();
                }
                catch (OperationCanceledException)
                {
                    ShowError("Conversion cancelled. Nothing was imported.");
                }
                catch (Exception exception)
                {
                    ShowError(exception.Message);
                }
                finally
                {
                    TryDeleteDirectory(temporary);
                    building = false;
                    build.IsEnabled = true;
                    addFiles.IsEnabled = true;
                    convertButton.IsEnabled = true;
                    cancel.Content = "Cancel";
                    buildProgress.IsVisible = false;
                    buildProgress.IsIndeterminate = false;
                    buildCts?.Dispose();
                    buildCts = null;
                }
            }
            catch (Exception exception)
            {
                ShowError(exception.Message);
            }
        };

        build.Click += async (_, _) =>
        {
            if (building)
            {
                return;
            }

            error.IsVisible = false;
            RefreshLint();
            if (lint.Text?.Contains("error:", StringComparison.OrdinalIgnoreCase) == true)
            {
                ShowError("Fix the manifest errors above before building the package.");
                return;
            }

            building = true;
            build.IsEnabled = false;
            addFiles.IsEnabled = false;
            convertButton.IsEnabled = false;
            cancel.Content = "Cancel build";
            status.IsVisible = true;
            status.Text = "Preparing…";
            buildProgress.IsVisible = true;
            buildProgress.Value = 0;

            string temporary = Path.Combine(Path.GetTempPath(), "vimm-build-" + Guid.NewGuid().ToString("N"));
            buildCts?.Dispose();
            buildCts = new CancellationTokenSource();
            CancellationToken buildToken = buildCts.Token;
            try
            {
                Directory.CreateDirectory(temporary);
                var request = new ModBuildRequest
                {
                    Name = name.Text ?? "",
                    Version = version.Text ?? "",
                    Author = author.Text ?? "",
                    Description = description.Text ?? "",
                    ConfigDestination = string.IsNullOrWhiteSpace(config.Text) ? null : config.Text,
                    Files = rows
                        .Select(row => new ModBuildFile(row.Source, row.Destination.Text ?? ""))
                        .ToList(),
                };

                var reporter = new Progress<ModBuildProgress>(value =>
                {
                    double percent = value.BytesTotal <= 0
                        ? 0
                        : Math.Clamp(value.BytesDone * 100d / value.BytesTotal, 0, 100);
                    buildProgress.Value = percent;
                    status.Text = $"Packing {value.FileName} · {value.FileIndex}/{value.FileCount} · "
                        + $"{PackageFetcher.FormatBytes(value.BytesDone)} of {PackageFetcher.FormatBytes(value.BytesTotal)}";
                });

                // Packing a multi-gigabyte archive must never run on the UI thread.
                ModBuildResult result = await Task.Run(
                    () => ModBuilder.Build(request, temporary, reporter, buildToken),
                    buildToken);

                status.Text = "Importing package…";
                buildProgress.IsIndeterminate = true;
                var (record, _) = await Task.Run(() => _viewModel.ImportAsync(result.PackagePath));
                imported = record;
                dialog.Close();
            }
            catch (OperationCanceledException)
            {
                ShowError("Build cancelled. Nothing was imported.");
            }
            catch (Exception exception)
            {
                ShowError(exception.Message);
            }
            finally
            {
                TryDeleteDirectory(temporary);
                building = false;
                build.IsEnabled = true;
                addFiles.IsEnabled = true;
                convertButton.IsEnabled = true;
                cancel.Content = "Cancel";
                buildProgress.IsVisible = false;
                buildProgress.IsIndeterminate = false;
                buildCts?.Dispose();
                buildCts = null;
            }
        };

        dialog.Closed += (_, _) => buildCts?.Cancel();

        RefreshLint();
        await dialog.ShowDialog(this);
        if (conversionSummary is not null)
        {
            await Dialogs.Info(this, "Converted package", conversionSummary);
        }

        SelectImported(imported);
    }

    // ------------------------------------------------------------ shared bits

    private void SelectImported(ModRecord? imported)
    {
        if (imported is null)
        {
            return;
        }

        _selectedModId = imported.Id;
        Go(Pages.Library);
        RefreshAll();
    }

    private static StackPanel Labeled(string label, Control field)
    {
        var stack = Ui.VStack(4);
        stack.Children.Add(Ui.Overline(label));
        stack.Children.Add(field);
        return stack;
    }

    private Window CreateStudioWindow(string title, double width, out StackPanel body)
    {
        body = Ui.VStack(14);
        var header = Ui.VStack(4);
        header.Children.Add(Ui.Text(title, "h2", true));
        header.Children.Add(Ui.AccentRule(3, 0));
        body.Children.Add(header);

        var scroll = new ScrollViewer
        {
            Content = body,
            MaxHeight = 620,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        };

        var card = new Border
        {
            Child = scroll,
            Margin = new Thickness(16),
            Padding = new Thickness(20),
            CornerRadius = new CornerRadius(18),
            Background = Ui.Brush("PanelBrush"),
            BorderBrush = Ui.Brush("LineBrush"),
            BorderThickness = new Thickness(1),
        };

        var dialog = new Window
        {
            Title = title,
            Width = width,
            SizeToContent = SizeToContent.Height,
            MaxHeight = 760,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ShowInTaskbar = false,
            Background = Ui.Brush("BgBrush"),
            Content = card,
        };
        Ui.BindFontToken(dialog, 13);
        return dialog;
    }

    private void RememberLink(string link)
    {
        var links = Settings.RecentLinks;
        links.RemoveAll(existing => string.Equals(existing, link, StringComparison.OrdinalIgnoreCase));
        links.Insert(0, link);
        while (links.Count > 8)
        {
            links.RemoveAt(links.Count - 1);
        }

        _services.Settings.Save();
    }

    private static string ShortHash(string value) =>
        value.Length <= 16 ? value : value[..16] + "…";

    private static string ShortLink(string link)
    {
        if (!Uri.TryCreate(link, UriKind.Absolute, out Uri? uri))
        {
            return link;
        }

        string file = Path.GetFileName(uri.AbsolutePath);
        string host = uri.Host.Replace("www.", "", StringComparison.OrdinalIgnoreCase);
        return file.Length > 0 ? $"{host}/{file}" : host;
    }

    private static string HostLabel(string link) =>
        Uri.TryCreate(link, UriKind.Absolute, out Uri? uri) && uri.Host.Length > 0
            ? uri.Host
            : link;

    private static string? ReadText(JsonNode? node) =>
        node is JsonValue value && value.GetValueKind() == System.Text.Json.JsonValueKind.String
            ? value.GetValue<string>()
            : null;

    private static void TryDeleteDirectory(string? path)
    {
        try
        {
            if (!string.IsNullOrEmpty(path) && Directory.Exists(path))
            {
                Directory.Delete(path, true);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // A leftover temp directory never affects the imported package.
        }
    }

    private static void TryDeleteFetched(string? path)
    {
        try
        {
            if (string.IsNullOrEmpty(path))
            {
                return;
            }

            if (File.Exists(path))
            {
                File.Delete(path);
            }
            else if (Directory.Exists(path))
            {
                Directory.Delete(path, true);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // A fetched leftover is never needed once the dialog has closed.
        }
    }
}
