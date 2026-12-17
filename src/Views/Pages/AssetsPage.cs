using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Automation;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using ViModManager.Core;
using ViModManager.Models;

namespace ViModManager.Views;

public partial class MainWindow
{
    private sealed record AssetEntry(string Source, string Destination, long Size);

    private readonly List<AssetEntry> _assetEntries = new();
    private List<ModRecord> _assetMods = new();
    private ComboBox _assetPackageBox = null!;
    private TextBox _assetFilter = null!;
    private StackPanel _assetListPanel = null!;
    private StackPanel _assetDetailPanel = null!;
    private TextBlock _assetCount = null!;
    private ModRecord? _assetMod;
    private AssetEntry? _assetSelected;
    private string? _assetArchivePath;
    private bool _assetRefreshing;
    private int _assetLoadGeneration;

    private const int AssetRowShowFooterThreshold = 200;

    private Control BuildAssetsPage()
    {
        var root = Ui.VStack(14);

        var pickBody = Ui.VStack(10);
        var header = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        var packageBlock = Ui.VStack(4);
        packageBlock.Children.Add(Ui.Overline("MOD"));
        _assetPackageBox = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
        AutomationProperties.SetName(_assetPackageBox, "Mod whose files are shown");
        AutomationProperties.SetHelpText(_assetPackageBox, "Use Up and Down to change the mod.");
        _assetPackageBox.SelectionChanged += (_, _) =>
        {
            if (!_assetRefreshing)
            {
                LoadAssetList();
            }
        };
        packageBlock.Children.Add(_assetPackageBox);
        header.Children.Add(packageBlock);

        _assetCount = Ui.Kicker("0 files");
        _assetCount.VerticalAlignment = VerticalAlignment.Bottom;
        _assetCount.Margin = new Thickness(12, 0, 0, 9);
        Grid.SetColumn(_assetCount, 1);
        header.Children.Add(_assetCount);
        pickBody.Children.Add(header);

        _assetFilter = Ui.Search("Filter files…", _ => RenderAssetList());
        pickBody.Children.Add(_assetFilter);
        root.Children.Add(Ui.Panel(pickBody, "panel"));

        var lower = new Grid { ColumnDefinitions = new ColumnDefinitions("1.25*,*") };

        var listBody = Ui.VStack(8);
        _assetListPanel = Ui.VStack(3);
        listBody.Children.Add(new ScrollViewer
        {
            Content = _assetListPanel,
            MaxHeight = 470,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        });
        lower.Children.Add(Ui.Panel(listBody, "panel"));

        _assetDetailPanel = Ui.VStack(10);
        var detail = Ui.Panel(_assetDetailPanel, "panel-soft");
        detail.Margin = new Thickness(14, 0, 0, 0);
        Grid.SetColumn(detail, 1);
        lower.Children.Add(detail);

        root.Children.Add(lower);
        return PageScroller(root);
    }

    private void RefreshAssets()
    {
        if (_assetPackageBox is null)
        {
            return;
        }

        _assetMods = _viewModel.Mods.ToList();
        int keep = _assetMod is null ? 0 : _assetMods.FindIndex(mod => mod.Id == _assetMod.Id);
        if (keep < 0)
        {
            keep = 0;
        }

        _assetRefreshing = true;
        try
        {
            _assetPackageBox.ItemsSource = _assetMods
                .Select(mod => $"{mod.Name}  ·  {mod.Kind}  ·  {mod.FileCount} file(s)")
                .ToList();
            _assetPackageBox.SelectedIndex = _assetMods.Count > 0 ? keep : -1;
        }
        finally
        {
            _assetRefreshing = false;
        }

        LoadAssetList();
    }

    private void LoadAssetList()
    {
        _assetEntries.Clear();
        _assetSelected = null;
        _assetArchivePath = null;
        _assetMod = null;

        int index = _assetPackageBox?.SelectedIndex ?? -1;
        if (index >= 0 && index < _assetMods.Count)
        {
            _assetMod = _assetMods[index];
        }

        if (_assetMod is null)
        {
            _assetCount.Text = "0 files";
            RenderAssetList();
            RenderAssetDetail();
            return;
        }

        var mod = _assetMod;
        string archive = Path.Combine(_services.ModsDir, mod.Package);
        if (!File.Exists(archive))
        {
            _assetCount.Text = "archive missing";
            RenderAssetList();
            RenderAssetDetail();
            return;
        }

        int generation = ++_assetLoadGeneration;
        _assetCount.Text = "Loading…";
        RenderAssetList();
        RenderAssetDetail();

        Task.Run(() =>
        {
            string? countText = null;
            var entries = new List<AssetEntry>();
            try
            {
                List<PackageFile> files;
                try
                {
                    files = _viewModel.FilesFor(mod).ToList();
                }
                catch (Exception)
                {
                    files = Packages.AutoFiles(archive);
                }

                if (files.Count == 0)
                {
                    files = Packages.AutoFiles(archive);
                }

                Dictionary<string, long> sizes = ReadEntrySizes(archive);
                foreach (PackageFile file in files)
                {
                    entries.Add(new AssetEntry(
                        file.Source,
                        file.Destination,
                        sizes.TryGetValue(file.Source, out long length) ? length : 0));
                }

                countText = entries.Count == 1 ? "1 file" : $"{entries.Count} files";
            }
            catch (Exception exception)
            {
                entries.Clear();
                entries.Add(new AssetEntry("", exception.Message, 0));
                countText = "unreadable";
            }

            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                if (generation != _assetLoadGeneration)
                {
                    return;
                }

                _assetEntries.Clear();
                _assetEntries.AddRange(entries);
                _assetArchivePath = archive;
                _assetCount.Text = countText ?? $"{_assetEntries.Count} files";
                RenderAssetList();
                RenderAssetDetail();
            });
        });
    }

    private void RenderAssetList()
    {
        if (_assetListPanel is null)
        {
            return;
        }

        Ui.Clear(_assetListPanel);
        string query = _assetFilter?.Text?.Trim().ToLowerInvariant() ?? "";

        if (_assetEntries.Count == 0)
        {
            _assetListPanel.Children.Add(Ui.Muted("Nothing to show.", true, 12));
            return;
        }

        if (_assetEntries.Count == 1 && _assetEntries[0].Source.Length == 0)
        {
            _assetListPanel.Children.Add(Ui.Muted(_assetEntries[0].Destination, true, 12));
            return;
        }

        var matches = _assetEntries
            .Where(entry => query.Length == 0
                || entry.Destination.Contains(query, StringComparison.OrdinalIgnoreCase)
                || entry.Source.Contains(query, StringComparison.OrdinalIgnoreCase))
            .ToList();

        if (matches.Count == 0)
        {
            _assetListPanel.Children.Add(Ui.Muted("No files match that filter.", true, 12));
            return;
        }

        foreach (AssetEntry entry in matches)
        {
            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto") };
            var name = Ui.Text(entry.Destination, "mono", true);
            name.VerticalAlignment = VerticalAlignment.Center;
            grid.Children.Add(name);

            var type = Ui.Badge(TypeLabel(entry.Destination), TypeVariant(entry.Destination));
            type.Margin = new Thickness(10, 0, 10, 0);
            Grid.SetColumn(type, 1);
            grid.Children.Add(type);

            var size = Ui.Muted(PackageFetcher.FormatBytes(entry.Size), false, 10.5);
            size.VerticalAlignment = VerticalAlignment.Center;
            size.MinWidth = 58;
            size.HorizontalAlignment = HorizontalAlignment.Right;
            Grid.SetColumn(size, 2);
            grid.Children.Add(size);

            var row = new Border
            {
                Child = grid,
                Padding = new Thickness(11, 8),
                CornerRadius = new CornerRadius(9),
                Cursor = new Cursor(StandardCursorType.Hand),
                Margin = new Thickness(0, 0, 0, 2),
                Focusable = true,
            };
            row.Classes.Add("palette-row");
            if (_assetSelected?.Source == entry.Source)
            {
                row.Classes.Add("highlight");
            }

            ToolTip.SetTip(row, entry.Source);
            AutomationProperties.SetName(row,
                $"{entry.Destination}. {TypeLabel(entry.Destination)}. {PackageFetcher.FormatBytes(entry.Size)}.");
            AutomationProperties.SetHelpText(row, "Enter opens this file's details.");
            var captured = entry;
            void OpenEntry()
            {
                _assetSelected = captured;
                RenderAssetList();
                RenderAssetDetail();
            }

            row.PointerPressed += (_, args) =>
            {
                if (!args.GetCurrentPoint(row).Properties.IsLeftButtonPressed)
                {
                    return;
                }

                OpenEntry();
            };
            row.KeyDown += (_, args) =>
            {
                if (args.Key is Key.Enter or Key.Space)
                {
                    args.Handled = true;
                    OpenEntry();
                }
            };

            _assetListPanel.Children.Add(row);
        }

        if (matches.Count > AssetRowShowFooterThreshold)
        {
            _assetListPanel.Children.Add(Ui.Muted(
                $"All {matches.Count:N0} matching file(s) are listed (of {_assetEntries.Count:N0} in this mod).",
                false, 10.5));
        }
    }

    private void RenderAssetDetail()
    {
        if (_assetDetailPanel is null)
        {
            return;
        }

        Ui.Clear(_assetDetailPanel);

        if (_assetMod is null)
        {
            _assetDetailPanel.Children.Add(Ui.Muted(
                _assetMods.Count == 0 ? "No mods yet. Add one first." : "Pick a mod.", true, 12));
            return;
        }

        if (_assetSelected is null)
        {
            _assetDetailPanel.Children.Add(Ui.Muted("Pick a file to see what it is and to override it.", true, 12));
            return;
        }

        AssetEntry entry = _assetSelected;
        _assetDetailPanel.Children.Add(Ui.Badge(TypeLabel(entry.Destination), TypeVariant(entry.Destination)));
        _assetDetailPanel.Children.Add(Ui.H2(Path.GetFileName(entry.Destination)));
        _assetDetailPanel.Children.Add(Ui.Mono(entry.Destination, true));
        _assetDetailPanel.Children.Add(Ui.Muted(
            $"{PackageFetcher.FormatBytes(entry.Size)} · {_assetMod.Name}", true, 11.5));

        if (ModClassifier.IsContainer(entry.Destination))
        {
            _assetDetailPanel.Children.Add(Ui.Muted(
                "Container: VI Mod Manager does not list files inside archives. The whole file is treated as an opaque payload and can be replaced.",
                true, 11));
        }

        var actions = Ui.VStack(8);
        actions.Children.Add(Ui.BusyBtn("Replace this file…", () => ReplaceAssetAsync(entry), "primary",
            "Choose a replacement file and build an override mod for this path."));
        if (ModClassifier.CanExtractEntry(entry.Destination))
        {
            actions.Children.Add(Ui.BusyBtn("Save file out…", () => ExtractAssetAsync(entry), "ghost",
                "Save this file out of the VI Mod Manager package. Does not open or parse archives."));
        }
        actions.Children.Add(Ui.Btn("Copy path", () =>
        {
            if (TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard)
            {
                _ = clipboard.SetTextAsync(entry.Destination);
            }
        }, "ghost", "Copy the destination path to the clipboard"));
        _assetDetailPanel.Children.Add(actions);

        _assetDetailPanel.Children.Add(Ui.Muted("Deploys to the same path — load it after the original.", true, 11));
    }

    private async Task ReplaceAssetAsync(AssetEntry entry)
    {
        if (_assetMod is null || _assetArchivePath is null)
        {
            return;
        }

        var picked = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Choose the replacement file",
            AllowMultiple = false,
            FileTypeFilter = new[]
            {
                new FilePickerFileType("All files") { Patterns = new[] { "*" } },
            },
        });

        string? file = picked.FirstOrDefault()?.TryGetLocalPath();
        if (string.IsNullOrEmpty(file) || !File.Exists(file))
        {
            return;
        }

        ModRecord source = _assetMod;
        string temporary = Path.Combine(Path.GetTempPath(), "vimm-override-" + Guid.NewGuid().ToString("N"));
        BeginBusy("Building override…");
        try
        {
            Directory.CreateDirectory(temporary);
            string author = Settings.DefaultAuthor.Trim();
            if (author.Length == 0)
            {
                author = source.Author;
            }

            var request = new ModBuildRequest
            {
                Name = $"{source.Name} — {Path.GetFileName(entry.Destination)}",
                Version = source.Version,
                Author = author,
                Description = $"Overrides {entry.Destination}",
                Files = new[] { new ModBuildFile(file, entry.Destination) },
            };

            ModBuildResult result = await Task.Run(() => ModBuilder.Build(request, temporary));
            var (record, _) = await Task.Run(() => _viewModel.ImportAsync(result.PackagePath));

            // Select the new override before the refresh so the Library never briefly shows the
            // previous mod as selected.
            _selectedModId = record.Id;
            RefreshAll();
            GoTab(Pages.Library, Tabs.LibraryMods);
        }
        catch (Exception exception)
        {
            await Dialogs.Info(this, "Override failed", exception.Message);
        }
        finally
        {
            EndBusy();
            TryDeleteDirectory(temporary);
        }
    }

    private async Task ExtractAssetAsync(AssetEntry entry)
    {
        if (_assetArchivePath is null)
        {
            return;
        }

        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Where should the file go?",
            AllowMultiple = false,
        });

        string? folder = folders.FirstOrDefault()?.TryGetLocalPath();
        if (string.IsNullOrEmpty(folder))
        {
            return;
        }

        string archive = _assetArchivePath;
        BeginBusy("Extracting…");
        try
        {
            string target = Path.Combine(folder, Path.GetFileName(entry.Destination));
            await Task.Run(() =>
            {
                using var zip = Packages.OpenArchive(archive);
                ZipArchiveEntry? zipEntry = zip.Entries.FirstOrDefault(candidate =>
                    string.Equals(candidate.FullName.Replace('\\', '/'), entry.Source, StringComparison.OrdinalIgnoreCase));
                if (zipEntry is null)
                {
                    throw new PackageException("That entry is no longer in the package.");
                }

                Packages.ExtractEntryToFile(zipEntry, target, createNew: true);
            });

            await Dialogs.Info(this, "Extracted", target);
        }
        catch (Exception exception)
        {
            await Dialogs.Info(this, "Could not extract", exception.Message);
        }
        finally
        {
            EndBusy();
        }
    }

    private static Dictionary<string, long> ReadEntrySizes(string archivePath)
    {
        var sizes = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        using var archive = Packages.OpenArchive(archivePath);
        foreach (ZipArchiveEntry entry in archive.Entries)
        {
            string name = entry.FullName.Replace('\\', '/');
            if (name.Length == 0 || name.EndsWith('/'))
            {
                continue;
            }

            sizes[name] = entry.Length;
        }

        return sizes;
    }

    private static string TypeLabel(string destination) => Path.GetExtension(destination).ToLowerInvariant() switch
    {
        ".ydd" or ".yft" or ".ydr" or ".ymap" or ".ytyp" or ".obj" or ".fbx" or ".glb" or ".gltf" => "Model",
        ".ytd" or ".dds" or ".png" or ".jpg" or ".jpeg" or ".tga" or ".bmp" => "Texture",
        ".dll" or ".lua" or ".asi" or ".cs" or ".js" or ".py" => "Script",
        ".awc" or ".oac" or ".wav" or ".mp3" or ".ogg" => "Audio",
        ".meta" or ".xml" or ".json" or ".ini" or ".dat" => "Data",
        ".rpf" or ".pak" or ".zip" or ".7z" or ".rar" => "Archive",
        _ => "File",
    };

    private static string? TypeVariant(string destination) => TypeLabel(destination) switch
    {
        "Model" => "good",
        "Texture" => "accent",
        "Script" => "warn",
        "Archive" => "accent",
        _ => null,
    };
}
