using System;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using ViModManager.Models;

namespace ViModManager.Views;

public partial class MainWindow
{
    private bool _windowStateReady;

    private const int DwmwaUseImmersiveDarkMode = 20;
    private const int DwmwaBorderColor = 34;
    private const int DwmwaCaptionColor = 35;
    private const int DwmwaTextColor = 36;

    [DllImport("dwmapi.dll", PreserveSig = true)]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    /// <summary>
    /// Matches the native title bar to the app palette. Without this a dark app keeps the
    /// default light-grey Windows caption above the content.
    /// </summary>
    private void ApplyWindowChrome()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        try
        {
            IntPtr handle = TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
            if (handle == IntPtr.Zero)
            {
                return;
            }

            ThemeManager.ThemePalette palette = ThemeManager.PaletteFor(Settings);
            bool light = ThemeManager.Contrast(palette.Background, Colors.Black)
                > ThemeManager.Contrast(palette.Background, Colors.White);
            int dark = light ? 0 : 1;
            DwmSetWindowAttribute(handle, DwmwaUseImmersiveDarkMode, ref dark, sizeof(int));

            int caption = ToColorRef(palette.Background);
            DwmSetWindowAttribute(handle, DwmwaCaptionColor, ref caption, sizeof(int));
            int border = caption;
            DwmSetWindowAttribute(handle, DwmwaBorderColor, ref border, sizeof(int));
            int text = ToColorRef(palette.Text);
            DwmSetWindowAttribute(handle, DwmwaTextColor, ref text, sizeof(int));
        }
        catch (Exception exception) when (
            exception is DllNotFoundException or EntryPointNotFoundException or InvalidOperationException)
        {
            // A platform without DWM keeps its default chrome.
        }
    }

    private static int ToColorRef(Color color) => color.R | color.G << 8 | color.B << 16;

    /// <summary>
    /// Applies the saved window size, position and maximized state before the shell is built.
    /// A saved position that is no longer on any connected screen is ignored so the window can
    /// never open off-screen after a monitor change.
    /// </summary>
    private void RestoreWindowState()
    {
        AppSettings settings = Settings;
        Width = Math.Max(AppSettings.MinWindowWidth, settings.WindowWidth);
        Height = Math.Max(AppSettings.MinWindowHeight, settings.WindowHeight);

        if (double.IsFinite(settings.WindowX) && double.IsFinite(settings.WindowY))
        {
            try
            {
                var candidate = new PixelRect(
                    (int)Math.Round(settings.WindowX),
                    (int)Math.Round(settings.WindowY),
                    (int)Math.Max(1, Width),
                    (int)Math.Max(1, Height));
                if (IsOnAnyScreen(candidate))
                {
                    WindowStartupLocation = WindowStartupLocation.Manual;
                    Position = new PixelPoint(candidate.X, candidate.Y);
                }
                else
                {
                    WindowStartupLocation = WindowStartupLocation.CenterScreen;
                }
            }
            catch (Exception exception) when (exception is InvalidOperationException or NotSupportedException)
            {
                // Window state is a convenience; the window still opens centered.
                WindowStartupLocation = WindowStartupLocation.CenterScreen;
            }
        }

        if (settings.WindowMaximized)
        {
            WindowState = WindowState.Maximized;
        }

        _windowStateReady = true;
    }

    private bool IsOnAnyScreen(PixelRect candidate)
    {
        foreach (var screen in Screens.All)
        {
            PixelRect area = screen.WorkingArea;
            bool overlapsX = candidate.X < area.Right && candidate.Right > area.X;
            bool overlapsY = candidate.Y < area.Bottom && candidate.Bottom > area.Y;
            if (overlapsX && overlapsY)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Saves the current size and position. Called on close; never writes outside local settings.</summary>
    private void SaveWindowState()
    {
        if (!_windowStateReady)
        {
            return;
        }

        AppSettings settings = Settings;
        settings.WindowMaximized = WindowState == WindowState.Maximized;
        if (WindowState == WindowState.Normal)
        {
            settings.WindowWidth = Width;
            settings.WindowHeight = Height;
            settings.WindowX = Position.X;
            settings.WindowY = Position.Y;
        }

        _services.Settings.Save();
    }
}
