using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Platform.Storage;
using ViModManager.Core;

namespace ViModManager.Views;

public partial class MainWindow
{
    private TextBlock _backupsInfo = null!;
    private TextBlock _installHints = null!;
    private StackPanel _scriptPanel = null!;
    private TextBlock _scriptInfo = null!;
    private ComboBox _scriptSetCombo = null!;
    private StackPanel _opaquePanel = null!;
    private TextBlock _opaqueInfo = null!;
    private string? _guardPath;
    private TargetGuardResult _guardResult = new(false, "", Array.Empty<string>());

    private Control BuildTargetPage()
    {
        var root = Ui.VStack(14);

        var (card, body) = SectionCard("Target path");
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto,Auto,Auto") };
        _targetPath = Ui.Field("Path to the deployment folder");
        row.Children.Add(_targetPath);

        var browse = Ui.BusyBtn("Browse", ChooseTargetAsync, "ghost chip");
        browse.Margin = new Thickness(10, 0, 8, 0);
        Grid.SetColumn(browse, 1);
        row.Children.Add(browse);

        var save = Ui.Btn("Save", SaveTarget, "primary chip");
        Grid.SetColumn(save, 2);
        row.Children.Add(save);

        var refresh = Ui.Btn("Rescan", RescanTarget, "ghost chip");
        refresh.Margin = new Thickness(8, 0, 8, 0);
        Grid.SetColumn(refresh, 3);
        row.Children.Add(refresh);

        var openExplorer = Ui.Btn("Open", () => RevealInExplorer(_services.Settings.Current.TargetPath.Trim()),
            "soft chip", "Open the target folder in File Explorer");
        Grid.SetColumn(openExplorer, 4);
        row.Children.Add(openExplorer);

        body.Children.Add(row);

        _targetInfo = Ui.Muted("No folder scanned yet.", true);
        body.Children.Add(_targetInfo);

        var hintRow = Ui.HStack(8);
        hintRow.Children.Add(Ui.Btn("Scan folder", ScanInstallHints, "ghost chip",
            "Read known executable names in the selected target folder"));
        _installHints = Ui.Muted("No folder scanned yet.", true, 11.5);
        hintRow.Children.Add(_installHints);
        body.Children.Add(hintRow);
        body.Children.Add(Ui.Muted(
            "Install hints are name observations only, not a compatibility claim. "
            + "GTA VI local folder targets: loose files only; "
            + ".rpf/.rpf9 containers stay opaque payloads. Not affiliated with Rockstar Games or Take-Two Interactive.",
            false, 10.5));
        root.Children.Add(card);

        var (scriptCard, scriptBody) = SectionCard("Script files (file-only)");
        scriptBody.Children.Add(Ui.Muted(
            "Lists user-supplied `.asi` files in the chosen folder. Disable/enable only renames the file to `.asi.disabled` and back. "
            + "No loader is installed, no code is injected, and no online-mode compatibility is claimed. Keep scripts disabled while playing online.",
            true, 11.5));
        _scriptInfo = Ui.Muted("Choose a target folder to scan.", true, 11.5);
        scriptBody.Children.Add(_scriptInfo);
        _scriptPanel = Ui.VStack(6);
        scriptBody.Children.Add(_scriptPanel);
        scriptBody.Children.Add(Ui.Btn("Rescan scripts", RefreshScripts, "ghost chip"));
        scriptBody.Children.Add(Ui.Rule(8, 2));
        scriptBody.Children.Add(Ui.Text("Saved script sets", null, true, 12.5));
        _scriptSetCombo = new ComboBox
        {
            PlaceholderText = "No script sets saved yet",
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        scriptBody.Children.Add(_scriptSetCombo);
        var scriptSetRow = new WrapPanel();
        scriptSetRow.Children.Add(Spaced(Ui.BusyBtn("Save current…", SaveScriptSetAsync, "ghost chip",
            "Save the current .asi file names only")));
        scriptSetRow.Children.Add(Spaced(Ui.BusyBtn("Apply set", ApplyScriptSetAsync, "soft chip",
            "Rename files only; no loader is installed")));
        scriptSetRow.Children.Add(Spaced(Ui.BusyBtn("Delete set", DeleteScriptSetAsync, "ghost chip")));
        scriptBody.Children.Add(scriptSetRow);
        scriptBody.Children.Add(Ui.Muted(
            "Applying a set renames only recorded .asi files that still exist; other scripts are untouched. "
            + "Nothing launches automatically. Keep scripts disabled while playing online.",
            true, 10.5));
        root.Children.Add(scriptCard);

        var (opaqueCard, opaqueBody) = SectionCard("Opaque containers (handoff only)");
        opaqueBody.Children.Add(Ui.Muted(
            "Lists `.rpf`/`.rpf9` and locally registered opaque file types in the chosen folder. "
            + "The manager never opens, decrypts or rebuilds them, launches no tool, and claims no compatibility. "
            + "Use an external explorer of your choice with files you are authorized to inspect.",
            true, 11.5));
        _opaqueInfo = Ui.Muted("Choose a target folder to scan.", true, 11.5);
        opaqueBody.Children.Add(_opaqueInfo);
        _opaquePanel = Ui.VStack(6);
        opaqueBody.Children.Add(_opaquePanel);
        var opaqueRow = new WrapPanel();
        opaqueRow.Children.Add(Spaced(Ui.Btn("Rescan containers", RefreshOpaqueContainers, "ghost chip")));
        opaqueRow.Children.Add(Spaced(Ui.BusyBtn("Export list…", ExportOpaqueInventoryAsync, "soft chip")));
        opaqueRow.Children.Add(Spaced(Ui.Btn("Adapters folder",
            () => OpenFolderInExplorer(_viewModel.OpaqueAdaptersDirectory), "ghost chip",
            "Open the folder for data-only extension descriptors")));
        opaqueBody.Children.Add(opaqueRow);
        root.Children.Add(opaqueCard);

        var lower = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*") };

        var contentsBody = Ui.VStack(10);
        contentsBody.Children.Add(Ui.SectionHeader("Directory preview"));
        _targetFolders = Ui.Mono("Select a folder to see its top-level layout.", true);
        contentsBody.Children.Add(Ui.Inset(_targetFolders, new Thickness(16)));
        lower.Children.Add(Ui.Panel(contentsBody, "panel"));

        var backupsBody = Ui.VStack(10);
        var backupsHeader = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto") };
        backupsHeader.Children.Add(Ui.H2("Backups"));
        var openBackups = Ui.Btn("Open", () => OpenFolderInExplorer(_services.BackupsDir), "soft chip",
            "Open the backups folder");
        openBackups.Margin = new Thickness(8, 0, 0, 0);
        Grid.SetColumn(openBackups, 1);
        backupsHeader.Children.Add(openBackups);
        var rescanBackups = Ui.Btn("Rescan", RefreshBackups, "ghost chip");
        rescanBackups.Margin = new Thickness(6, 0, 0, 0);
        Grid.SetColumn(rescanBackups, 2);
        backupsHeader.Children.Add(rescanBackups);
        backupsBody.Children.Add(backupsHeader);

        _backupsInfo = Ui.Muted("Scanning…", true, 11.5);
        backupsBody.Children.Add(Ui.Inset(_backupsInfo, new Thickness(16)));

        var backups = Ui.Panel(backupsBody, "panel-soft");
        backups.Margin = new Thickness(16, 0, 0, 0);
        Grid.SetColumn(backups, 1);
        lower.Children.Add(backups);

        root.Children.Add(lower);
        return PageScroller(root);
    }

    /// <summary>
    /// The guard enumerates processes and writes a probe file, so a cached result is reused until
    /// the target changes or the user presses Rescan. Deployment still re-checks in BuildPlan.
    /// </summary>
    private void RescanTarget()
    {
        _guardPath = null;
        RefreshTarget();
    }

    private void RefreshTarget()
    {
        string path = _services.Settings.Current.TargetPath.Trim();
        bool hasPath = path.Length > 0 && Directory.Exists(path);
        TargetGuardResult guard;
        if (!string.Equals(path, _guardPath, StringComparison.OrdinalIgnoreCase))
        {
            guard = hasPath
                ? TargetGuard.Check(path)
                : new TargetGuardResult(false, "", Array.Empty<string>());
            _guardPath = path;
            _guardResult = guard;
        }
        else
        {
            guard = _guardResult;
        }

        bool usable = hasPath && guard.Allowed;

        _targetChip.Text = !hasPath ? "NO TARGET" : guard.Allowed ? "TARGET READY" : "TARGET BLOCKED";
        _targetChip.Foreground = Ui.Brush(usable ? "GoodBrush" : "MutedBrush");
        _targetChipBorder.Background = Ui.Brush(usable ? "GoodSoftBrush" : "PanelBrush");
        _targetChipBorder.BorderBrush = Ui.Brush(usable ? "GoodBrush" : "LineStrongBrush");
        _sideTargetPath.Text = hasPath ? path : "Not set";
        _statusDot.Background = Ui.Brush(usable ? "GoodBrush" : "MutedBrush");

        if (_pageIndex != 4 || _targetPath is null || _targetInfo is null || _targetFolders is null)
        {
            return;
        }

        if (!hasPath)
        {
            _targetPath.Text = path;
            _targetInfo.Text = path.Length == 0
                ? "No folder selected."
                : "That folder no longer exists.";
            _targetFolders.Text = "Select a folder to inspect its top-level layout.";
        }
        else
        {
            _targetPath.Text = path;
            TargetFolderInfo info = _viewModel.InspectTarget(path);
            _targetInfo.Text =
                $"{info.TopLevelFiles:N0} file(s) at the top level · {FormatBytes(info.TopLevelBytes)} · {info.Folders.Count} subfolder(s)"
                + (guard.Allowed ? "" : $"\n⚠ {guard.Message}");

            if (info.Folders.Count == 0)
            {
                _targetFolders.Text = "No subfolders at the top level.";
            }
            else
            {
                var builder = new StringBuilder();
                builder.AppendLine($"{info.Folders.Count} subfolder(s)");
                foreach (string folder in info.Folders)
                {
                    builder.AppendLine($"  /{folder}");
                }

                _targetFolders.Text = builder.ToString().TrimEnd();
            }
        }

        if (hasPath)
        {
            ScanInstallHints();
        }

        RefreshBackups();
        RefreshScripts();
        RefreshScriptSets();
        RefreshOpaqueContainers();
    }

    /// <summary>Read-only executable-name check inside the folder the user already selected.</summary>
    private void ScanInstallHints()
    {
        if (_installHints is null)
        {
            return;
        }

        string path = _services.Settings.Current.TargetPath.Trim();
        if (!Directory.Exists(path))
        {
            _installHints.Text = "Choose an existing target folder first.";
            return;
        }

        var hints = GameLocator.InspectFolder(path);
        _installHints.Text = hints.Count == 0
            ? "No known executable names found in this folder."
            : string.Join("\n", hints.Select(hint => $"{hint.Name} · {hint.Edition} · {hint.Path}"));
    }

    private void RefreshScripts()
    {
        if (_scriptPanel is null || _scriptInfo is null)
        {
            return;
        }

        Ui.Clear(_scriptPanel);
        string path = _services.Settings.Current.TargetPath.Trim();
        ScriptScanResult result = _viewModel.ScanScripts(path);
        _scriptInfo.Text = result.Message;
        if (!Directory.Exists(path))
        {
            return;
        }

        foreach (ScriptFileEntry script in result.Files.Take(40))
        {
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
            row.Children.Add(Ui.Mono($"{script.RelativePath} · {FormatBytes(script.Bytes)}", true));
            string relative = script.RelativePath;
            bool enable = !script.Enabled;
            var toggle = Ui.Btn(
                enable ? "Enable" : "Disable",
                () =>
                {
                    _viewModel.SetScriptEnabled(path, relative, enable);
                    RefreshScripts();
                },
                enable ? "ghost chip" : "soft chip",
                enable ? "Rename .asi.disabled back to .asi" : "Rename .asi to .asi.disabled");
            toggle.Margin = new Thickness(10, 0, 0, 0);
            Grid.SetColumn(toggle, 1);
            row.Children.Add(toggle);
            _scriptPanel.Children.Add(row);
        }

        if (result.Files.Count > 40)
        {
            _scriptPanel.Children.Add(Ui.Muted($"+{result.Files.Count - 40} more script file(s).", true, 11));
        }
    }

    private void RefreshScriptSets()
    {
        if (_scriptSetCombo is null)
        {
            return;
        }

        string? selected = (_scriptSetCombo.SelectedItem as ScriptSet)?.Name;
        IReadOnlyList<ScriptSet> sets = _viewModel.ScriptSets();
        _scriptSetCombo.Items.Clear();
        foreach (ScriptSet set in sets)
        {
            _scriptSetCombo.Items.Add(set);
        }

        if (selected is not null)
        {
            _scriptSetCombo.SelectedItem = sets.FirstOrDefault(set =>
                string.Equals(set.Name, selected, StringComparison.OrdinalIgnoreCase));
        }
    }

    private async Task SaveScriptSetAsync()
    {
        string path = _services.Settings.Current.TargetPath.Trim();
        if (!Directory.Exists(path))
        {
            await Dialogs.Info(this, "Script sets", "Choose an existing target folder first.");
            return;
        }

        string? name = await Dialogs.Prompt(this, "Save script set",
            "Name for the current .asi enabled/disabled state:", "");
        if (string.IsNullOrWhiteSpace(name))
        {
            return;
        }

        try
        {
            ScriptSet set = _viewModel.SaveScriptSet(name, path);
            RefreshScriptSets();
            await Dialogs.Info(this, "Script sets",
                $"Saved “{set.Name}” with {set.Files.Count} script file state(s).\nNo script bytes were copied.");
        }
        catch (PackageException exception)
        {
            await Dialogs.Info(this, "Script sets", exception.Message);
        }
    }

    private async Task ApplyScriptSetAsync()
    {
        if (_scriptSetCombo?.SelectedItem is not ScriptSet set)
        {
            await Dialogs.Info(this, "Script sets", "Choose a saved script set first.");
            return;
        }

        string path = _services.Settings.Current.TargetPath.Trim();
        if (!Directory.Exists(path))
        {
            await Dialogs.Info(this, "Script sets", "Choose an existing target folder first.");
            return;
        }

        bool confirmed = await Dialogs.Confirm(this, "Apply script set",
            $"Rename user-supplied .asi files in {path} to match “{set.Name}”?\n\n"
            + "This only renames files between .asi and .asi.disabled. It does not install a loader, "
            + "inject code, or check online-mode rules. Keep scripts disabled while playing online.",
            "Apply");
        if (!confirmed)
        {
            return;
        }

        try
        {
            ScriptSetResult result = _viewModel.ApplyScriptSet(set, path);
            RefreshScripts();
            string details = result.Errors.Count == 0
                ? ""
                : "\n\n" + string.Join("\n", result.Errors.Take(8));
            await Dialogs.Info(this, "Script sets", result.Message + details);
        }
        catch (PackageException exception)
        {
            await Dialogs.Info(this, "Script sets", exception.Message);
        }
    }

    private async Task DeleteScriptSetAsync()
    {
        if (_scriptSetCombo?.SelectedItem is not ScriptSet set)
        {
            await Dialogs.Info(this, "Script sets", "Choose a saved script set first.");
            return;
        }

        bool confirmed = await Dialogs.Confirm(this, "Delete script set",
            $"Remove the saved script set “{set.Name}”? Files in the target folder are not changed.",
            "Delete", true);
        if (!confirmed)
        {
            return;
        }

        _viewModel.DeleteScriptSet(set);
        RefreshScriptSets();
    }

    private void RefreshOpaqueContainers()
    {
        if (_opaquePanel is null || _opaqueInfo is null)
        {
            return;
        }

        Ui.Clear(_opaquePanel);
        string path = _services.Settings.Current.TargetPath.Trim();
        OpaqueContainerScan result = _viewModel.ScanOpaqueContainers(path);
        _opaqueInfo.Text = result.Message;
        if (result.Errors.Count > 0)
        {
            _opaqueInfo.Text += "\n" + string.Join("\n", result.Errors.Take(3));
        }

        foreach (OpaqueContainerEntry entry in result.Files.Take(40))
        {
            string full = Path.Combine(result.Path, entry.RelativePath.Replace('/', Path.DirectorySeparatorChar));
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto") };
            row.Children.Add(Ui.Mono(
                $"{entry.RelativePath} · {FormatBytes(entry.Bytes)} · {entry.AdapterName}", true));

            var copy = Ui.Btn("Copy", () =>
            {
                if (TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard)
                {
                    _ = clipboard.SetTextAsync(full);
                }
            }, "ghost chip", "Copy the full path for an external tool");
            copy.Margin = new Thickness(8, 0, 0, 0);
            Grid.SetColumn(copy, 1);
            row.Children.Add(copy);

            var open = Ui.Btn("Open", () => RevealInExplorer(full), "ghost chip",
                "Reveal this whole file in File Explorer");
            open.Margin = new Thickness(6, 0, 0, 0);
            Grid.SetColumn(open, 2);
            row.Children.Add(open);

            _opaquePanel.Children.Add(row);
        }

        if (result.Files.Count > 40)
        {
            _opaquePanel.Children.Add(Ui.Muted(
                $"+{result.Files.Count - 40} more opaque container(s). Export the list for the full inventory.",
                true, 11));
        }
    }

    private async Task ExportOpaqueInventoryAsync()
    {
        string path = _services.Settings.Current.TargetPath.Trim();
        OpaqueContainerScan scan = _viewModel.ScanOpaqueContainers(path);
        if (scan.Path.Length == 0)
        {
            await Dialogs.Info(this, "Opaque containers", "Choose an existing target folder first.");
            return;
        }

        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Export opaque container inventory",
            SuggestedFileName = "opaque-containers.json",
            DefaultExtension = "json",
            FileTypeChoices = new[]
            {
                new FilePickerFileType("JSON inventory") { Patterns = new[] { "*.json" } },
            },
        });

        string? destination = file?.TryGetLocalPath();
        if (destination is null)
        {
            return;
        }

        try
        {
            string saved = _viewModel.ExportOpaqueManifest(destination, scan);
            await Dialogs.Info(this, "Opaque containers",
                $"Saved {scan.Files.Count} entry/entries to\n{saved}\n\nThis file contains paths and sizes only.");
        }
        catch (Exception exception) when (exception is PackageException or IOException
            or UnauthorizedAccessException)
        {
            await Dialogs.Info(this, "Opaque containers", exception.Message);
        }
    }

    /// <summary>Real backup inventory: what would be restored if packages were unloaded right now.</summary>
    private void RefreshBackups()
    {
        if (_backupsInfo is null)
        {
            return;
        }

        string root = _services.BackupsDir;
        if (!Directory.Exists(root))
        {
            _backupsInfo.Text = "No backups yet.";
            return;
        }

        int installs = 0;
        long files = 0;
        long bytes = 0;
        DateTime newest = DateTime.MinValue;
        try
        {
            installs = Directory.EnumerateDirectories(root).Count();
            foreach (string file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
            {
                files++;
                if (files > 200_000)
                {
                    continue;
                }

                try
                {
                    var info = new FileInfo(file);
                    bytes += info.Length;
                    if (info.LastWriteTimeUtc > newest)
                    {
                        newest = info.LastWriteTimeUtc;
                    }
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    // A locked backup still counts as a file.
                }
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _backupsInfo.Text = "Backups folder is not readable.";
            return;
        }

        if (files == 0)
        {
            _backupsInfo.Text = "No backups yet. Originals are copied here before any file is replaced.";
            return;
        }

        string size = files > 200_000 ? "200,000+ files" : $"{files:N0} file(s)";
        _backupsInfo.Text =
            $"{installs} install(s) · {size} · {FormatBytes(bytes)}"
            + (newest == DateTime.MinValue ? "" : $"\nNewest {newest.ToLocalTime():yyyy-MM-dd HH:mm}");
    }

    private static string FormatBytes(long bytes)
    {
        if (bytes < 1024)
        {
            return $"{bytes:N0} B";
        }

        if (bytes < 1024 * 1024)
        {
            return $"{bytes / 1024.0:N1} KB";
        }

        if (bytes < 1024L * 1024 * 1024)
        {
            return $"{bytes / (1024.0 * 1024.0):N1} MB";
        }

        return $"{bytes / (1024.0 * 1024.0 * 1024.0):N2} GB";
    }
}
