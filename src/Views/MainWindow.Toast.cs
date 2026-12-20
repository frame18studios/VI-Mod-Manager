using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using ViModManager.Core;

namespace ViModManager.Views;

public partial class MainWindow
{
    private const int MaxToasts = 3;
    private StackPanel _toastHost = null!;
    private readonly List<Border> _toasts = new();
    private readonly List<IDisposable> _toastTimers = new();
    private int _toastSequence;

    private void BuildToastHost()
    {
        _toastHost = new StackPanel
        {
            Spacing = 8,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, 22, 22),
            MaxWidth = 430,
            IsHitTestVisible = true,
        };
        AutomationProperties.SetName(_toastHost, "Notifications");
        AutomationProperties.SetLiveSetting(_toastHost, AutomationLiveSetting.Polite);
        _toastHost.ZIndex = 200;
        Grid.SetColumnSpan(_toastHost, 2);
        RootGrid.Children.Add(_toastHost);
    }

    /// <summary>
    /// Shows a transient status message. Errors use the danger tone; reversible outcomes pass an
    /// action (for example Undo) so the user can act without hunting for a button.
    /// </summary>
    internal void Notify(
        string text,
        string tone = "info",
        string? actionLabel = null,
        Func<Task>? action = null,
        double seconds = 5.0)
    {
        if (_toastHost is null || string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        int id = ++_toastSequence;
        string normalized = tone is "good" or "warn" or "danger" ? tone : "info";

        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        var message = Ui.Text(text, "toast-text", true);
        message.VerticalAlignment = VerticalAlignment.Center;
        row.Children.Add(message);

        var buttons = Ui.HStack(6);
        buttons.VerticalAlignment = VerticalAlignment.Center;
        buttons.Margin = new Thickness(12, 0, 0, 0);

        Border toast = null!;
        if (actionLabel is not null && action is not null)
        {
            var act = new Button
            {
                Content = actionLabel,
                VerticalAlignment = VerticalAlignment.Center,
                IsTabStop = true,
            };
            act.Classes.Add("soft");
            act.Classes.Add("chip");
            AutomationProperties.SetName(act, actionLabel);
            act.Click += async (_, _) =>
            {
                DismissToast(toast);
                try
                {
                    await action();
                }
                catch (Exception exception)
                {
                    NotifyError(actionLabel, exception);
                }
            };
            buttons.Children.Add(act);
        }

        var close = new Button
        {
            Content = "✕",
            VerticalAlignment = VerticalAlignment.Center,
            MinWidth = 26,
            MinHeight = 26,
            Padding = new Thickness(6, 1),
            IsTabStop = true,
        };
        close.Classes.Add("ghost");
        close.Classes.Add("chip");
        AutomationProperties.SetName(close, "Dismiss notification");
        ToolTip.SetTip(close, "Dismiss notification");
        buttons.Children.Add(close);
        Grid.SetColumn(buttons, 1);
        row.Children.Add(buttons);

        toast = new Border
        {
            Child = row,
            Tag = id,
            Opacity = 0,
            Transitions = new Avalonia.Animation.Transitions
            {
                new Avalonia.Animation.DoubleTransition
                {
                    Property = Visual.OpacityProperty,
                    Duration = TimeSpan.FromMilliseconds(140),
                },
            },
        };
        toast.Classes.Add("toast");
        if (normalized != "info")
        {
            toast.Classes.Add("toast-" + normalized);
        }

        AutomationProperties.SetName(toast, text);
        AutomationProperties.SetLiveSetting(toast,
            normalized == "danger" ? AutomationLiveSetting.Assertive : AutomationLiveSetting.Polite);

        close.Click += (_, _) => DismissToast(toast);

        _toasts.Add(toast);
        _toastHost.Children.Add(toast);
        Dispatcher.UIThread.Post(() => toast.Opacity = 1, DispatcherPriority.Background);
        while (_toasts.Count > MaxToasts)
        {
            DismissToast(_toasts[0]);
        }

        double lifetime = normalized == "danger" ? Math.Max(seconds, 8.0) : seconds;
        IDisposable timer = DispatcherTimer.RunOnce(
            () => DismissToast(toast),
            TimeSpan.FromSeconds(lifetime),
            DispatcherPriority.Background);
        _toastTimers.Add(timer);
        if (_toastTimers.Count > MaxToasts * 2)
        {
            _toastTimers.RemoveRange(0, _toastTimers.Count - MaxToasts * 2);
        }
    }

    private void DismissToast(Border toast)
    {
        if (toast is null)
        {
            return;
        }

        _toasts.Remove(toast);
        _toastHost?.Children.Remove(toast);
    }

    /// <summary>Marks the last reversible action as failed without throwing from a UI handler.</summary>
    internal void NotifyUndoAvailable(string message)
    {
        if (_viewModel.UndoLabel is not { } label)
        {
            return;
        }

        Notify(message, "good", "Undo", UndoFromToastAsync, seconds: 7.0);
        RefreshShellState();
    }

    private async Task UndoFromToastAsync()
    {
        await UndoLastAsync();
    }

    /// <summary>
    /// Central error surface for guarded UI actions. The full exception is logged locally and the
    /// user gets a danger toast with a Details dialog instead of a silent log line.
    /// </summary>
    public void NotifyError(string description, Exception exception)
    {
        AppLog.Error($"Action '{description}' failed.", exception);
        string text = $"{description} failed: {exception.Message}";
        Notify(text, "danger", "Details", async () =>
        {
            await Dialogs.Info(this, "Something went wrong",
                $"{description} failed.\n\n{exception.GetType().Name}: {exception.Message}");
        }, seconds: 10.0);
    }
}
