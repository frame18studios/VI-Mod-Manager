using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace ViModManager.Views;

/// <summary>Crisp filled 24x24 vector icons and brand mark for VI Mod Manager.</summary>
internal static class Icons
{
    // Filled Material-style 24x24 paths (render cleanly in PathIcon and inherit Foreground)
    public const string Overview = "M4,4 H10 A1,1 0 0 1 11,5 V10 A1,1 0 0 1 10,11 H4 A1,1 0 0 1 3,10 V5 A1,1 0 0 1 4,4 Z M14,4 H20 A1,1 0 0 1 21,5 V10 A1,1 0 0 1 20,11 H14 A1,1 0 0 1 13,10 V5 A1,1 0 0 1 14,4 Z M4,13 H10 A1,1 0 0 1 11,14 V19 A1,1 0 0 1 10,20 H4 A1,1 0 0 1 3,19 V14 A1,1 0 0 1 4,13 Z M14,13 H20 A1,1 0 0 1 21,14 V19 A1,1 0 0 1 20,20 H14 A1,1 0 0 1 13,19 V14 A1,1 0 0 1 14,13 Z";
    public const string Library = "M12,2 L2,7 L12,12 L22,7 L12,2 Z M4.2,11.1 L2,12.2 L12,17.2 L22,12.2 L19.8,11.1 L12,15 L4.2,11.1 Z M4.2,15.6 L2,16.7 L12,21.7 L22,16.7 L19.8,15.6 L12,19.5 L4.2,15.6 Z";
    public const string Order = "M3,5 H15 V7 H3 V5 Z M3,11 H15 V13 H3 V11 Z M3,17 H11 V19 H3 V17 Z M18,7 L18,16.2 L15.4,13.6 L14,15 L19,20 L24,15 L22.6,13.6 L20,16.2 L20,7 H18 Z";
    public const string Profiles = "M6,3 H18 A2,2 0 0 1 20,5 V21 L12,17.4 L4,21 V5 A2,2 0 0 1 6,3 Z";
    public const string Target = "M10,4 L12,6 H20 A2,2 0 0 1 22,8 V18 A2,2 0 0 1 20,20 H4 A2,2 0 0 1 2,18 V6 A2,2 0 0 1 4,4 H10 Z";
    public const string History = "M13,3 A9,9 0 0 0 4,12 H1 L4.9,15.9 L5,16 L9,12 H6 A7,7 0 1 1 8.1,16.9 L6.6,18.4 A9,9 0 1 0 13,3 Z M12,8 V13 L16.2,15.5 L17,14.2 L13.5,12.2 V8 H12 Z";
    public const string Customization = "M3,6 H13 V8 H3 V6 Z M17,6 H21 V8 H17 V6 Z M15,4 A3,3 0 1 0 15,10 A3,3 0 1 0 15,4 Z M3,11 H7 V13 H3 V11 Z M11,11 H21 V13 H11 V11 Z M9,9 A3,3 0 1 0 9,15 A3,3 0 1 0 9,9 Z M3,16 H14 V18 H3 V16 Z M18,16 H21 V18 H18 V16 Z M16,14 A3,3 0 1 0 16,20 A3,3 0 1 0 16,14 Z";

    public const string Settings = "M19.14,12.94c0.04-0.3,0.06-0.61,0.06-0.94c0-0.32-0.02-0.64-0.07-0.94l2.03-1.58c0.18-0.14,0.23-0.41,0.12-0.61l-1.92-3.32c-0.12-0.22-0.37-0.29-0.59-0.22l-2.39,0.96c-0.5-0.38-1.03-0.7-1.62-0.94L14.4,2.81c-0.04-0.24-0.24-0.41-0.48-0.41h-3.84c-0.24,0-0.43,0.17-0.47,0.41L9.25,5.35C8.66,5.59,8.12,5.92,7.63,6.29L5.24,5.33c-0.22-0.08-0.47,0-0.59,0.22L2.74,8.87C2.62,9.08,2.66,9.34,2.86,9.48l2.03,1.58C4.84,11.36,4.8,11.69,4.8,12s0.02,0.64,0.07,0.94l-2.03,1.58c-0.18,0.14-0.23,0.41-0.12,0.61l1.92,3.32c0.12,0.22,0.37,0.29,0.59,0.22l2.39-0.96c0.5,0.38,1.03,0.7,1.62,0.94l0.36,2.54c0.05,0.24,0.24,0.41,0.48,0.41h3.84c0.24,0,0.44-0.17,0.47-0.41l0.36-2.54c0.59-0.24,1.13-0.56,1.62-0.94l2.39,0.96c0.22,0.08,0.47,0,0.59-0.22l1.92-3.32c0.12-0.22,0.07-0.47-0.12-0.61L19.14,12.94z M12,15.6c-1.98,0-3.6-1.62-3.6-3.6s1.62-3.6,3.6-3.6s3.6,1.62,3.6,3.6S13.98,15.6,12,15.6z";
    public const string Search = "M15.5,14h-0.8l-0.3-0.3c1-1.1,1.6-2.6,1.6-4.2C16,5.9,13.1,3,9.5,3S3,5.9,3,9.5S5.9,16,9.5,16c1.6,0,3.1-0.6,4.2-1.6l0.3,0.3v0.8l5,5l1.5-1.5L15.5,14z M9.5,14C7,14,5,12,5,9.5S7,5,9.5,5S14,7,14,9.5S12,14,9.5,14z";
    public const string Link = "M3.9,12c0-1.71,1.39-3.1,3.1-3.1h4V7H7c-2.76,0-5,2.24-5,5s2.24,5,5,5h4v-1.9H7C5.69,15.1,3.9,13.71,3.9,12z M8,13h8v-2H8V13z M17,7h-4v1.9h4c1.71,0,3.1,1.39,3.1,3.1s-1.39,3.1-3.1,3.1h-4V17h4c2.76,0,5-2.24,5-5S19.76,7,17,7z";
    public const string Download = "M19,9h-4V3H9v6H5l7,7L19,9z M5,18v2h14v-2H5z";
    public const string Build = "M19,3H5A2,2 0 0 0 3,5V19A2,2 0 0 0 5,21H19A2,2 0 0 0 21,19V5A2,2 0 0 0 19,3M17,13H13V17H11V13H7V11H11V7H13V11H17V13Z";
    public const string Palette = "M12,3c-4.97,0-9,4.03-9,9s4.03,9,9,9c0.83,0,1.5-0.67,1.5-1.5c0-0.39-0.15-0.74-0.39-1.01c-0.23-0.26-0.38-0.61-0.38-0.99c0-0.83,0.67-1.5,1.5-1.5H16c2.76,0,5-2.24,5-5C21,6.58,17.03,3,12,3z M6.5,12C5.67,12,5,11.33,5,10.5S5.67,9,6.5,9S8,9.67,8,10.5S7.33,12,6.5,12z M9.5,8C8.67,8,8,7.33,8,6.5S8.67,5,9.5,5S11,5.67,11,6.5S10.33,8,9.5,8z M14.5,8C13.67,8,13,7.33,13,6.5S13.67,5,14.5,5S16,5.67,16,6.5S15.33,8,14.5,8z M17.5,12c-0.83,0-1.5-0.67-1.5-1.5S16.67,9,17.5,9S19,9.67,19,10.5S18.33,12,17.5,12z";
    public const string Shield = "M12,1L3,5v6c0,5.55,3.84,10.74,9,12c5.16-1.26,9-6.45,9-12V5L12,1z";
    public const string Star = "M12,17.27L18.18,21l-1.64-7.03L22,9.24l-7.19-0.61L12,2L9.19,8.63L2,9.24l5.46,4.73L5.82,21L12,17.27z";
    public const string Info = "M12,2A10,10 0 0 1 22,12A10,10 0 0 1 12,22A10,10 0 0 1 2,12A10,10 0 0 1 12,2M13,17V11H11V17H13M13,9V7H11V9H13Z";
    public const string Zap = "M11,21h-1l1,-7H7.5c-0.88,0 -0.33,-0.75 -0.31,-0.78C8.48,10.94 10.42,7.54 13.01,3h1l-1,7h3.51c0.4,0 0.62,0.19 0.4,0.66C12.97,17.55 11,21 11,21z";
    public const string Assets = "M20,6 H4 V8 H20 V6 Z M5,9 H19 V20 H5 V9 Z M9,11 V13 H15 V11 H9 Z";
    public const string Import = "M11,3 H13 V12.2 L16.6,8.6 L18,10 L12,16 L6,10 L7.4,8.6 L11,12.2 V3 Z M4,18 H20 V20 H4 V18 Z";
    public const string Deploy = "M7,4 L20,12 L7,20 V4 Z";
    public const string FolderOpen = "M14,3 H21 V10 H19 V6.4 L11.7,13.7 L10.3,12.3 L17.6,5 H14 V3 Z M5,5 H11 V7 H5 V19 H17 V13 H19 V19 A2,2 0 0 1 17,21 H5 A2,2 0 0 1 3,19 V7 A2,2 0 0 1 5,5 Z";
    public const string Check = "M9,16.2 L4.8,12 L3.4,13.4 L9,19 L21,7 L19.6,5.6 L9,16.2 Z";
    public const string Warning = "M1,21 H23 L12,2 L1,21 Z M13,18 H11 V16 H13 V18 Z M13,14 H11 V10 H13 V14 Z";
    public const string Health = "M12,2 L4,6 V11 C4,16.5 7.6,20.7 12,22 C16.4,20.7 20,16.5 20,11 V6 Z M13,7 H11 V10 H8 V12 H11 V17 H13 V12 H16 V10 H13 Z";
    public const string Trash = "M9,3 H15 L16,4 H20 V6 H4 V4 H8 Z M6,7 H18 V20 A1,1 0 0 1 17,21 H7 A1,1 0 0 1 6,20 Z M9,10 V18 H11 V10 Z M13,10 V18 H15 V10 Z";
    public const string Refresh = "M17.65,6.35 C16.2,4.9 14.21,4 12,4 A8,8 0 0,0 4,12 A8,8 0 0,0 12,20 C15.73,20 18.84,17.45 19.73,14 H17.65 C16.83,16.33 14.61,18 12,18 A6,6 0 0,1 6,12 A6,6 0 0,1 12,6 C13.66,6 15.14,6.69 16.22,7.78 L13,11 H20 V4 Z";

    public static PathIcon Vector(string pathData, double size = 15, IBrush? foreground = null)
    {
        var icon = new PathIcon
        {
            Data = StreamGeometry.Parse(pathData),
            Width = size,
            Height = size,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        if (foreground is not null)
        {
            icon.Foreground = foreground;
        }

        return icon;
    }

    public static PathIcon Tinted(string pathData, double size, string brushKey) =>
        Vector(pathData, size, Ui.Brush(brushKey));

    /// <summary>Matches the abstract stacked-module mark in Assets/vimm-logo.svg.</summary>
    public static Border LogoMark(double size = 46)
    {
        var canvas = new Canvas
        {
            Width = 64,
            Height = 64,
        };

        AddModule(canvas, 14, 14, 36, 9, Ui.Brush("AccentGradientBrush"));
        AddModule(canvas, 21, 27.5, 29, 9, Ui.Brush("TextBrush"));
        AddModule(canvas, 12, 41, 36, 9, Ui.Brush("AccentGradientBrush"));

        var viewbox = new Viewbox
        {
            Width = size - 4,
            Height = size - 4,
            Stretch = Stretch.Uniform,
            Child = canvas,
        };

        return new Border
        {
            Width = size,
            Height = size,
            CornerRadius = new CornerRadius(size * 0.28),
            Background = Ui.Brush("LogoContainerBrush"),
            BorderBrush = Ui.Brush("AccentLineBrush"),
            BorderThickness = new Thickness(1.5),
            VerticalAlignment = VerticalAlignment.Center,
            Child = viewbox,
        };
    }

    private static void AddModule(Canvas canvas, double left, double top, double width, double height, IBrush fill)
    {
        var module = new Border
        {
            Width = width,
            Height = height,
            CornerRadius = new CornerRadius(height / 2),
            Background = fill,
        };
        Canvas.SetLeft(module, left);
        Canvas.SetTop(module, top);
        canvas.Children.Add(module);
    }
}
