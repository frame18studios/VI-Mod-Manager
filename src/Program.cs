using System;
using System.IO;
using Avalonia;
using ViModManager.Core;

namespace ViModManager;

internal static class Program
{
    /// <summary>True when this launch came from a vmm:// link that was handed to the data root.</summary>
    public static bool HasProtocolRequest { get; private set; }

    [STAThread]
    public static void Main(string[] args)
    {
        // Headless commands (doctor, list, verify, diagnostics) never open a window.
        if (Cli.TryRun(args))
        {
            return;
        }

        HasProtocolRequest = UriProtocol.TryParseInstall(args, out string? url);
        if (HasProtocolRequest && url is not null)
        {
            try
            {
                UriProtocol.QueueRequest(url);
            }
            catch (Exception exception) when (exception is ArgumentException or IOException
                or UnauthorizedAccessException or NotSupportedException or InvalidOperationException)
            {
                HasProtocolRequest = false;
            }
        }

        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .LogToTrace();
}
