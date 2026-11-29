using System;
using System.IO;
using System.Linq;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using ViModManager.Core;

namespace ViModManager.Views;

public partial class MainWindow
{
    private TextBlock _backupsInfo = null!;
    private TextBlock _installHints = null!;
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
            + "GTA VI folder targets (Xbox build via external runner): loose files only; "
            + ".rpf/.rpf9 containers stay opaque payloads. Not affiliated with Rockstar Games or Take-Two Interactive.",
            false, 10.5));
        root.Children.Add(card);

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
