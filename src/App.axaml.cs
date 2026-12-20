using System;
using System.IO;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Layout;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using ViModManager.Core;
using ViModManager.Views;
namespace ViModManager;

public partial class App : Application
{
    private static DataRootLock? _instanceLock;

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        Avalonia.Threading.Dispatcher.UIThread.UnhandledException += (_, eventArgs) =>
        {
            CrashReporter.Report("UI thread", eventArgs.Exception);
            eventArgs.Handled = true;
            try
            {
                if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime { MainWindow: MainWindow window })
                {
                    window.NotifyError("Unexpected error", eventArgs.Exception);
                }
            }
            catch (Exception)
            {
                // The error surface itself must not re-enter the crash.
            }
        };

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var startup = System.Diagnostics.Stopwatch.StartNew();
            string appRoot = AppServices.ResolveRoot();

            // Refuse a newer/corrupt data root before taking the lock or constructing any store,
            // so a newer root is never written to or replaced.
            try
            {
                DataSchema.EnsureSupported(Path.Combine(appRoot, "data"));
            }
            catch (Exception exception) when (
                exception is UnsupportedDataSchemaException or DataSchemaException)
            {
                desktop.MainWindow = BuildDataRootBlockedWindow(desktop, exception.Message);
                base.OnFrameworkInitializationCompleted();
                return;
            }

            if (!DataRootLock.TryAcquire(appRoot, out var lockHandle, out string? reason))
            {
                // A second launch from vmm:// only delivers its link through the data root. The
                // running instance is watching that folder, so this process exits quietly.
                if (Program.HasProtocolRequest)
                {
                    desktop.Shutdown();
                    base.OnFrameworkInitializationCompleted();
                    return;
                }

                desktop.MainWindow = BuildAlreadyRunningWindow(desktop, reason);
                base.OnFrameworkInitializationCompleted();
                return;
            }

            _instanceLock = lockHandle;
            AppServices services;
            try
            {
                services = new AppServices();
            }
            catch (Exception exception) when (
                exception is UnsupportedDataSchemaException or DataSchemaException)
            {
                // Never fall back to fresh defaults for a root this build cannot safely read.
                desktop.MainWindow = BuildDataRootBlockedWindow(desktop, exception.Message);
                base.OnFrameworkInitializationCompleted();
                return;
            }

            ThemeManager.Apply(services.Settings.Current);
            if (string.IsNullOrWhiteSpace(services.Settings.Current.TargetPath)
                && !string.IsNullOrWhiteSpace(services.Settings.Current.GamePath))
            {
                // Older builds kept these apart; with one folder the target follows the game.
                services.Settings.Current.TargetPath = services.Settings.Current.GamePath;
                services.Settings.Save();
            }

            LogFont("body", "avares://ViModManager/Assets/Fonts/GeneralSans#General Sans");
            LogFont("display", "avares://ViModManager/Assets/Fonts/CabinetGrotesk#Cabinet Grotesk");
            LogFont("page", "avares://ViModManager/Assets/Fonts/Zodiak#Zodiak");
            LogFont("prose", "avares://ViModManager/Assets/Fonts/Lora#Lora");
            LogFont("mono", "avares://ViModManager/Assets/Fonts/AzeretMono#Azeret Mono");
            AppLog.Info($"Startup: services ready in {startup.ElapsedMilliseconds} ms.");
            AppLog.Info($"Startup: theme applied in {startup.ElapsedMilliseconds} ms.");
            desktop.MainWindow = new MainWindow(services);
            AppLog.Info($"Startup: main window constructed in {startup.ElapsedMilliseconds} ms.");
        }

        base.OnFrameworkInitializationCompleted();
    }

    private static Window BuildDataRootBlockedWindow(
        IClassicDesktopStyleApplicationLifetime desktop,
        string reason)
    {
        var close = new Button
        {
            Content = "Close",
            Width = 96,
            HorizontalAlignment = HorizontalAlignment.Right,
        };
        close.Click += (_, _) => desktop.Shutdown();

        string root = AppServices.ResolveRoot();
        return new Window
        {
            Title = "VI Mod Manager data root blocked",
            Width = 620,
            Height = 300,
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
            Content = new StackPanel
            {
                Spacing = 14,
                Margin = new Thickness(24),
                Children =
                {
                    new TextBlock
                    {
                        Text = "This data folder was not opened",
                        FontSize = 18,
                        FontWeight = FontWeight.SemiBold,
                        TextWrapping = TextWrapping.Wrap,
                    },
                    new TextBlock
                    {
                        Text = reason,
                        TextWrapping = TextWrapping.Wrap,
                    },
                    new TextBlock
                    {
                        Text = "Data root: " + root,
                        TextWrapping = TextWrapping.Wrap,
                        Opacity = 0.72,
                    },
                    close,
                },
            },
        };
    }

    private static Window BuildAlreadyRunningWindow(
        IClassicDesktopStyleApplicationLifetime desktop,
        string? reason)
    {
        var close = new Button
        {
            Content = "Close",
            Width = 96,
            HorizontalAlignment = HorizontalAlignment.Right,
        };
        close.Click += (_, _) => desktop.Shutdown();

        return new Window
        {
            Title = "VI Mod Manager",
            Width = 520,
            Height = 240,
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
            Content = new StackPanel
            {
                Spacing = 16,
                Margin = new Thickness(24),
                Children =
                {
                    new TextBlock
                    {
                        Text = "VI Mod Manager is already running",
                        FontSize = 18,
                        FontWeight = FontWeight.SemiBold,
                        TextWrapping = TextWrapping.Wrap,
                    },
                    new TextBlock
                    {
                        Text = reason ?? "Another instance is using this data folder.",
                        TextWrapping = TextWrapping.Wrap,
                    },
                    close,
                },
            },
        };
    }

    private static void LogFont(string role, string family)
    {
        try
        {
            var fontFamily = FontFamily.Parse(family);
            bool normal = FontManager.Current.TryGetGlyphTypeface(new Typeface(fontFamily), out _);
            bool semiBold = FontManager.Current.TryGetGlyphTypeface(
                new Typeface(fontFamily, FontStyle.Normal, FontWeight.SemiBold), out _);
            AppLog.Info($"Startup: {role} font resolved (normal={normal}, semibold={semiBold}): {family}");
        }
        catch (Exception exception)
        {
            AppLog.Warn($"Startup: {role} font failed: {exception.Message}");
        }
    }
}
