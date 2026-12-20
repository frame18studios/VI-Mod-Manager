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
using ViModManager.Core;

namespace ViModManager.Views;

public static class Dialogs
{
    public static async Task Info(Window owner, string title, string message)
    {
        var (dialog, body) = Create(owner, title);
        body.Children.Add(Body(message));
        var close = Ui.Btn("OK", dialog.Close, "primary");
        close.HorizontalAlignment = HorizontalAlignment.Right;
        close.MinWidth = 104;
        body.Children.Add(close);
        dialog.Opened += (_, _) => close.Focus();
        await dialog.ShowDialog(owner);
    }

    public static async Task<bool> Confirm(Window owner, string title, string message, string confirmText = "Confirm", bool danger = false)
    {
        var (dialog, body) = Create(owner, title);
        body.Children.Add(Body(message));

        bool confirmed = false;
        var buttons = Ui.HStack(10);
        buttons.HorizontalAlignment = HorizontalAlignment.Right;
        var cancel = Ui.Btn("Cancel", dialog.Close, "ghost");
        var accept = Ui.Btn(confirmText, () =>
        {
            confirmed = true;
            dialog.Close();
        }, danger ? "danger" : "primary");
        buttons.Children.Add(cancel);
        buttons.Children.Add(accept);
        body.Children.Add(buttons);

        // Safe default: focus Cancel, not the destructive/confirm action. Esc cancels; Enter on a
        // focused control activates it. Keyboard can never confirm a dangerous action by accident.
        dialog.Opened += (_, _) => cancel.Focus();
        await dialog.ShowDialog(owner);
        return confirmed;
    }

    /// <summary>
    /// One itemized confirmation for the missing packages of an imported modpack. The caller only
    /// builds a download queue when this dialog is accepted.
    /// </summary>
    public static async Task<bool> ModpackQueue(
        Window owner,
        string title,
        string intro,
        ModpackQueuePlan plan)
    {
        var (dialog, body) = Create(owner, title);
        body.Children.Add(Body(intro));

        var details = new StackPanel { Spacing = 8 };
        if (plan.Items.Count > 0)
        {
            var rows = new StackPanel { Spacing = 8 };
            foreach (ModpackQueueItem item in plan.Items.Take(30))
            {
                var row = Ui.VStack(2);
                row.Children.Add(Ui.Text(item.Label, null, true, 13, FontWeight.SemiBold));
                var meta = new List<string> { HostOf(item.Url) };
                if (item.Length is long length && length > 0)
                {
                    meta.Add(FormatBytes(length));
                }

                if (item.Sha256.Length == 64)
                {
                    meta.Add("sha256 " + item.Sha256[..12] + "…");
                }
                else
                {
                    meta.Add("no saved hash");
                }

                row.Children.Add(Ui.Muted(string.Join(" · ", meta), true, 11));
                rows.Children.Add(Ui.Inset(row, new Thickness(10, 8)));
            }

            if (plan.Items.Count > 30)
            {
                rows.Children.Add(Ui.Muted($"+ {plan.Items.Count - 30} more queued link(s)"));
            }

            details.Children.Add(rows);
        }

        foreach (string label in plan.WithoutLinks.Take(8))
        {
            details.Children.Add(Ui.Text("Manual import · " + label, "muted", true, 12));
        }

        if (plan.WithoutLinks.Count > 8)
        {
            details.Children.Add(Ui.Muted(
                $"+ {plan.WithoutLinks.Count - 8} more mod(s) without a saved link."));
        }

        foreach (string warning in plan.Warnings.Take(6))
        {
            details.Children.Add(Ui.Text("! " + warning, "muted", true));
        }

        if (details.Children.Count > 0)
        {
            body.Children.Add(new ScrollViewer
            {
                Content = details,
                MaxHeight = 300,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            });
        }

        bool confirmed = false;
        var buttons = Ui.HStack(10);
        buttons.HorizontalAlignment = HorizontalAlignment.Right;
        buttons.Children.Add(Ui.Btn("Cancel", dialog.Close, "ghost"));
        var accept = Ui.Btn(
            plan.Items.Count == 1 ? "Queue download" : $"Queue {plan.Items.Count} downloads",
            () =>
            {
                confirmed = true;
                dialog.Close();
            },
            "primary");
        accept.IsEnabled = plan.Items.Count > 0;
        buttons.Children.Add(accept);
        body.Children.Add(buttons);

        var cancel2 = (Button)buttons.Children[0];
        dialog.Opened += (_, _) => cancel2.Focus();
        await dialog.ShowDialog(owner);
        return confirmed;
    }

    public static async Task<string?> Prompt(Window owner, string title, string label, string initialValue = "")
    {
        var (dialog, body) = Create(owner, title);
        body.Children.Add(Body(label));
        var field = Ui.Field("", initialValue);
        body.Children.Add(field);

        string? result = null;
        var buttons = Ui.HStack(10);
        buttons.HorizontalAlignment = HorizontalAlignment.Right;
        var cancel = Ui.Btn("Cancel", dialog.Close, "ghost");
        var accept = Ui.Btn("Save", () =>
        {
            result = field.Text;
            dialog.Close();
        }, "primary");
        buttons.Children.Add(cancel);
        buttons.Children.Add(accept);
        body.Children.Add(buttons);

        dialog.Opened += (_, _) =>
        {
            field.Focus();
            field.SelectAll();
        };

        field.KeyDown += (_, args) =>
        {
            if (args.Key != Key.Enter)
            {
                return;
            }

            args.Handled = true;
            result = field.Text;
            dialog.Close();
        };

        await dialog.ShowDialog(owner);
        return result;
    }

    /// <summary>Multi-line text prompt used for the ASI load order. Returns null on cancel.</summary>
    public static async Task<string?> PromptMultiline(
        Window owner,
        string title,
        string label,
        string initialValue,
        int height = 180)
    {
        var (dialog, body) = Create(owner, title);
        body.Children.Add(Body(label));
        var field = new TextBox
        {
            Text = initialValue,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.NoWrap,
            Height = height,
            IsTabStop = true,
        };
        AutomationProperties.SetName(field, label);
        body.Children.Add(field);

        string? result = null;
        var buttons = Ui.HStack(10);
        buttons.HorizontalAlignment = HorizontalAlignment.Right;
        buttons.Children.Add(Ui.Btn("Cancel", dialog.Close, "ghost"));
        buttons.Children.Add(Ui.Btn("Save", () =>
        {
            result = field.Text;
            dialog.Close();
        }, "primary"));
        body.Children.Add(buttons);

        dialog.Opened += (_, _) =>
        {
            field.Focus();
            field.CaretIndex = field.Text?.Length ?? 0;
        };
        await dialog.ShowDialog(owner);
        return result;
    }

    /// <summary>
    /// Shows a compact pre-deploy plan. Deploy stays disabled while any blocker exists, so a
    /// blocked plan cannot be acknowledged into a write.
    /// </summary>
    public static async Task<bool> DeployPlan(Window owner, string title, DeploymentPlan plan)
    {
        var (dialog, body) = Create(owner, title);
        body.Children.Add(Ui.Text(
            $"{plan.AddCount} new · {plan.ReplacesExistingCount} replacing existing · " +
            $"{plan.ScriptFileCount} script file(s) · {FormatBytes(plan.BytesToWrite)} to write · " +
            $"{FormatBytes(plan.BytesToBackup)} to back up",
            "stat"));

        body.Children.Add(Ui.Text(
            plan.FreeSpaceAfter >= 0
                ? $"{FormatBytes(plan.FreeSpaceAfter)} free on the target volume after this deploy."
                : $"{FormatBytes(-plan.FreeSpaceAfter)} short on the target volume; free some space first.",
            plan.FreeSpaceAfter >= 0 ? "muted" : "danger",
            wrap: true));

        var rows = new StackPanel { Spacing = 5 };
        foreach (var entry in plan.Entries.Take(40))
        {
            var row = Ui.HStack(10);
            var badge = Ui.Text(entry.Action.ToUpperInvariant(), "kicker");
            badge.MinWidth = 56;
            row.Children.Add(badge);
            row.Children.Add(Ui.Mono(entry.Destination, wrap: true));
            rows.Children.Add(row);
        }

        if (plan.Entries.Count > 40)
        {
            rows.Children.Add(Ui.Muted($"+ {plan.Entries.Count - 40} more file(s)"));
        }

        body.Children.Add(new ScrollViewer
        {
            Content = rows,
            MaxHeight = 240,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        });

        foreach (string warning in plan.Warnings.Take(6))
        {
            body.Children.Add(Ui.Text("! " + warning, "muted", wrap: true));
        }

        foreach (string blocker in plan.Blockers.Take(6))
        {
            body.Children.Add(Ui.Text("× " + blocker, "danger", wrap: true));
        }

        bool confirmed = false;
        var buttons = Ui.HStack(10);
        buttons.HorizontalAlignment = HorizontalAlignment.Right;
        buttons.Children.Add(Ui.Btn("Cancel", dialog.Close, "ghost"));
        var accept = Ui.Btn("Deploy", () =>
        {
            confirmed = true;
            dialog.Close();
        }, "primary");
        accept.IsEnabled = plan.CanDeploy;
        buttons.Children.Add(accept);
        body.Children.Add(buttons);

        var cancel = (Button)buttons.Children[0];
        dialog.Opened += (_, _) => cancel.Focus();
        await dialog.ShowDialog(owner);
        return confirmed;
    }

    private static string HostOf(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) ? uri.Host : url;

    private static string FormatBytes(long bytes)
    {
        if (bytes >= 1024L * 1024 * 1024)
        {
            return $"{bytes / (1024.0 * 1024 * 1024):0.##} GiB";
        }

        if (bytes >= 1024L * 1024)
        {
            return $"{bytes / (1024.0 * 1024):0.##} MiB";
        }

        return $"{bytes} B";
    }

    private static (Window Dialog, StackPanel Body) Create(Window owner, string title)
    {
        var body = new StackPanel { Spacing = 16 };

        var header = Ui.VStack(5);
        header.Children.Add(Ui.Kicker("VI MOD MANAGER"));
        header.Children.Add(Ui.Text(title, "h2", true));
        header.Children.Add(Ui.AccentRule(3, 0));
        body.Children.Add(header);

        var card = new Border
        {
            Child = body,
            Margin = new Thickness(18),
            Padding = new Thickness(22),
            CornerRadius = new CornerRadius(18),
            Background = Ui.Brush("PanelBrush"),
            BorderBrush = Ui.Brush("LineBrush"),
            BorderThickness = new Thickness(1),
            BoxShadow = new BoxShadows(new BoxShadow
            {
                OffsetX = 0,
                OffsetY = 24,
                Blur = 64,
                Spread = 0,
                Color = Color.Parse("#66000000"),
            }),
        };

        var dialog = new Window
        {
            Title = title,
            Width = 520,
            MaxHeight = 720,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ShowInTaskbar = false,
            Background = Ui.Brush("BgBrush"),
            Content = card,
        };
        Ui.BindFontToken(dialog, 13);

        dialog.KeyDown += (_, args) =>
        {
            if (args.Key == Key.Escape)
            {
                args.Handled = true;
                dialog.Close();
            }
        };

        return (dialog, body);
    }

    private static Control Body(string message)
    {
        var text = new TextBlock
        {
            Text = message,
            TextWrapping = TextWrapping.Wrap,
            Foreground = Ui.Brush("TextBrush"),
        };
        text.Classes.Add("prose");
        Ui.BindTextTokens(text, 14);

        return new ScrollViewer
        {
            Content = text,
            MaxHeight = 420,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        };
    }
}
