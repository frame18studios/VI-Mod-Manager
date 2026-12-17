using System;
using Avalonia;
using Avalonia.Controls;
using ViModManager.Models;

namespace ViModManager.Views;

public partial class MainWindow
{
    private bool _windowStateReady;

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
