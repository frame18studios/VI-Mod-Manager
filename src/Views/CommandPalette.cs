using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace ViModManager.Views;

/// <summary>Modal quick-switcher over pages, mods, profiles and actions (Ctrl+K).</summary>
public partial class MainWindow
{
    private sealed record PaletteItem(
        string Title,
        string Subtitle,
        string Icon,
        Func<Task> Invoke,
        string Scope = "action");

    private readonly List<string> _paletteRecent = new();
    private bool _paletteOpen;

    private void RememberPaletteItem(string title)
    {
        _paletteRecent.Remove(title);
        _paletteRecent.Insert(0, title);
        while (_paletteRecent.Count > 6)
        {
            _paletteRecent.RemoveAt(_paletteRecent.Count - 1);
        }
    }

    private async Task ShowCommandPaletteAsync()
    {
        if (_paletteOpen)
        {
            return;
        }

        _paletteOpen = true;
        try
        {
            var items = new List<PaletteItem>();
            for (int index = 0; index < Sections.Length; index++)
            {
                int target = index;
                int position = Array.IndexOf(NavOrder, index) + 1;
                items.Add(new PaletteItem(
                    Sections[index].Title,
                    $"{Sections[index].Group} · {Sections[index].Subtitle} · Ctrl+{position}",
                    Sections[index].Icon,
                    () =>
                    {
                        Go(target);
                        return Task.CompletedTask;
                    },
                    "page"));
            }

            foreach (var mod in _viewModel.Mods)
            {
                var captured = mod;
                items.Add(new PaletteItem(
                    mod.Name,
                    $"Mod · {mod.Kind} · {(mod.Enabled ? "Enabled" : "Disabled")} · {(mod.Installed ? "Deployed" : "Not deployed")}",
                    Icons.Library,
                    () =>
                    {
                        SelectMod(captured.Id);
                        return Task.CompletedTask;
                    },
                    "mod"));
            }

            foreach (var profile in _viewModel.Profiles())
            {
                var capturedProfile = profile;
                int enabled = profile.Enabled.Count(entry => entry.Value);
                items.Add(new PaletteItem(
                    profile.Name,
                    $"Profile · {enabled} enabled mod(s) · switch and deploy the difference",
                    Icons.Profiles,
                    () => SwitchProfileAsync(capturedProfile),
                    "profile"));
            }

            items.Add(new PaletteItem("Add mods", "Import files, fetch a link, or build a mod", Icons.Import,
                ShowAddModsAsync));
            items.Add(new PaletteItem("Import folder", "Pack an unpacked folder", Icons.Import,
                ImportFolderAsync));
            items.Add(new PaletteItem("Deploy all enabled", "Copy every enabled mod into the target (Ctrl+D)", Icons.Deploy,
                LoadAllAsync));
            items.Add(new PaletteItem("Unload all", "Restore every backed-up file", Icons.Warning,
                UnloadAllAsync));
            if (_viewModel.UndoLabel is { } undoLabel)
            {
                items.Add(new PaletteItem("Undo last action", undoLabel + " (Ctrl+Z)", Icons.Shield,
                    UndoLastAsync));
            }

            items.Add(new PaletteItem("Load order conflicts", "Open the overlap panel in Load order", Icons.Warning,
                () =>
                {
                    Go(Pages.LoadOrder);
                    return Task.CompletedTask;
                }));
            if (_viewModel.Get(_selectedModId) is { } selectedMod)
            {
                items.Add(new PaletteItem("Resolve dependencies",
                    $"Show the deploy order and missing requirements for {selectedMod.Name}", Icons.Shield,
                    () => ResolveDependenciesAsync(selectedMod)));
                if (selectedMod.SourceUrl.Length > 0)
                {
                    items.Add(new PaletteItem("Check for update",
                        $"Read the saved source page for {selectedMod.Name} (no download)", Icons.Shield,
                        () => CheckModUpdateAsync(selectedMod)));
                    items.Add(new PaletteItem("Update from source",
                        $"Download and replace {selectedMod.Name} after confirmation", Icons.Import,
                        () => UpdateModAsync(selectedMod)));
                }

                items.Add(new PaletteItem("Replace mod from file",
                    $"Update {selectedMod.Name}, keeping its place and settings", Icons.Import,
                    ReplaceSelectedAsync));
            }

            if (_viewModel.Get(_selectedModId) is { Installed: true } deployed)
            {
                items.Add(new PaletteItem("Check deployed files",
                    $"Verify {deployed.Name} against its archive", Icons.Shield,
                    AuditSelectedAsync));
                items.Add(new PaletteItem("Repair deployed files",
                    $"Re-extract missing or changed files for {deployed.Name}", Icons.Deploy,
                    RepairSelectedAsync));
            }

            items.Add(new PaletteItem("Toggle density", "Compact or comfortable spacing", Icons.Customization,
                () =>
                {
                    ToggleDensity();
                    return Task.CompletedTask;
                }));
            items.Add(new PaletteItem("Target folder", "Set or inspect the mod deployment folder", Icons.FolderOpen,
                () =>
                {
                    Go(Pages.Target);
                    return Task.CompletedTask;
                }));
            items.Add(new PaletteItem("Appearance", "Theme, colour, corner style, density", Icons.Palette,
                () =>
                {
                    Go(Pages.Settings);
                    return Task.CompletedTask;
                }));
            items.Add(new PaletteItem("Keyboard shortcuts", "F1 opens the full list", Icons.Info,
                ShowShortcutSheetAsync));

            var dialog = new Window
            {
                Title = "Jump to",
                Width = 620,
                Height = 470,
                CanResize = false,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                ShowInTaskbar = false,
                Background = Brushes.Transparent,
                TransparencyLevelHint = new[] { WindowTransparencyLevel.AcrylicBlur, WindowTransparencyLevel.Blur },
                SystemDecorations = SystemDecorations.None,
            };

            var query = new TextBox
            {
                Watermark = "Type a page, mod or action…  (> actions, @ profiles)",
                MinHeight = 44,
                Margin = new Thickness(0, 0, 0, 10),
            };
            Ui.BindFontToken(query, 14);
            AutomationProperties.SetName(query, "Search pages, mods, profiles and actions");
            AutomationProperties.SetHelpText(query,
                "Type to filter. > shows actions only, @ shows profiles. Up and Down move, Enter opens, Escape closes.");

            var list = Ui.VStack(3);
            var scroller = new ScrollViewer
            {
                Content = list,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                MaxHeight = 330,
            };

            var empty = Ui.Muted("Nothing matches that search.", true, 12);

            var rows = new List<(PaletteItem Item, Border Row)>();
            int selected = 0;

            void Highlight()
            {
                for (int index = 0; index < rows.Count; index++)
                {
                    var row = rows[index].Row;
                    bool active = index == selected;
                    if (active && !row.Classes.Contains("highlight"))
                    {
                        row.Classes.Add("highlight");
                    }
                    else if (!active && row.Classes.Contains("highlight"))
                    {
                        row.Classes.Remove("highlight");
                    }
                }
            }

            void ActivateItem(PaletteItem item)
            {
                dialog.Close();
                RememberPaletteItem(item.Title);
                Ui.RunGuarded(this, item.Title, item.Invoke);
            }

            void Rebuild()
            {
                string raw = query.Text?.Trim() ?? "";
                string scope = "";
                string text = raw;
                if (raw.StartsWith('>'))
                {
                    scope = "action";
                    text = raw[1..].Trim();
                }
                else if (raw.StartsWith('@'))
                {
                    scope = "profile";
                    text = raw[1..].Trim();
                }

                var matches = items
                    .Where(item => (scope.Length == 0 || item.Scope == scope)
                        && (text.Length == 0
                            || item.Title.Contains(text, StringComparison.OrdinalIgnoreCase)
                            || item.Subtitle.Contains(text, StringComparison.OrdinalIgnoreCase)))
                    .Select((item, index) => (Item: item, Index: index))
                    .OrderBy(pair => text.Length == 0 && scope.Length == 0
                        ? RecentRank(pair.Item.Title, pair.Index)
                        : pair.Index)
                    .Select(pair => pair.Item)
                    .Take(40)
                    .ToList();

                list.Children.Clear();
                rows.Clear();

                foreach (var item in matches)
                {
                    var content = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
                    var icon = Icons.Vector(item.Icon, 15, Ui.Brush("MutedBrush"));
                    icon.Margin = new Thickness(0, 0, 12, 0);
                    content.Children.Add(icon);

                    var textBlock = Ui.VStack(1);
                    textBlock.Children.Add(Ui.Text(item.Title, null, false, 13, FontWeight.SemiBold));
                    textBlock.Children.Add(Ui.Muted(item.Subtitle, true, 10.5));
                    Grid.SetColumn(textBlock, 1);
                    content.Children.Add(textBlock);

                    var row = new Border
                    {
                        Child = content,
                        Padding = new Thickness(12, 9),
                        CornerRadius = new CornerRadius(10),
                        Focusable = true,
                    };
                    row.Classes.Add("palette-row");
                    AutomationProperties.SetName(row, $"{item.Title}. {item.Subtitle}");
                    AutomationProperties.SetHelpText(row, "Enter opens. Escape closes the palette.");

                    var captured = item;
                    row.PointerPressed += (_, args) =>
                    {
                        if (args.GetCurrentPoint(row).Properties.IsLeftButtonPressed)
                        {
                            ActivateItem(captured);
                        }
                    };
                    row.KeyDown += (_, args) =>
                    {
                        if (args.Key is Key.Enter or Key.Space)
                        {
                            args.Handled = true;
                            ActivateItem(captured);
                        }
                    };

                    int position = rows.Count;
                    row.GotFocus += (_, _) =>
                    {
                        selected = position;
                        Highlight();
                    };

                    list.Children.Add(row);
                    rows.Add((item, row));
                }

                if (matches.Count == 0)
                {
                    list.Children.Add(empty);
                }

                selected = 0;
                Highlight();
            }

            void Move(int delta)
            {
                if (rows.Count == 0)
                {
                    return;
                }

                selected = (selected + delta + rows.Count) % rows.Count;
                Highlight();
                var target = rows[selected].Row;
                target.BringIntoView();
            }

            void Activate()
            {
                if (rows.Count == 0)
                {
                    return;
                }

                ActivateItem(rows[Math.Clamp(selected, 0, rows.Count - 1)].Item);
            }

            query.TextChanged += (_, _) => Rebuild();
            query.KeyDown += (_, args) =>
            {
                switch (args.Key)
                {
                    case Key.Down:
                        args.Handled = true;
                        Move(1);
                        break;
                    case Key.Up:
                        args.Handled = true;
                        Move(-1);
                        break;
                    case Key.Enter:
                        args.Handled = true;
                        Activate();
                        break;
                    case Key.Escape:
                        args.Handled = true;
                        dialog.Close();
                        break;
                }
            };

            var header = Ui.HStack(8);
            header.Children.Add(Ui.Kicker("COMMAND PALETTE"));
            var hint = Ui.Muted("· > actions · @ profiles · Enter opens · Esc closes", false, 10.5);
            hint.VerticalAlignment = VerticalAlignment.Center;
            header.Children.Add(hint);

            var body = Ui.VStack(0);
            body.Children.Add(header);
            body.Children.Add(query);
            body.Children.Add(scroller);

            var shell = new Border
            {
                Child = body,
                Padding = new Thickness(16),
                CornerRadius = new CornerRadius(18),
                Background = Ui.Brush("PanelBrush"),
                BorderBrush = Ui.Brush("AccentLineBrush"),
                BorderThickness = new Thickness(1),
                BoxShadow = new BoxShadows(new BoxShadow
                {
                    OffsetX = 0,
                    OffsetY = 30,
                    Blur = 80,
                    Spread = 0,
                    Color = Color.Parse("#88000000"),
                }),
                Margin = new Thickness(10),
            };
            dialog.Content = shell;

            // Escape closes from any focus (query or a row).
            dialog.KeyDown += (_, args) =>
            {
                if (args.Key == Key.Escape)
                {
                    args.Handled = true;
                    dialog.Close();
                }
            };

            dialog.Opened += (_, _) =>
            {
                Rebuild();
                query.Focus();
            };

            await dialog.ShowDialog(this);
        }
        finally
        {
            _paletteOpen = false;
        }
    }

    private int RecentRank(string title, int fallback)
    {
        int index = _paletteRecent.IndexOf(title);
        return index >= 0 ? index : _paletteRecent.Count + fallback;
    }
}
