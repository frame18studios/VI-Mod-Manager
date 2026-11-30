using System;
using System.IO;
using System.Runtime.InteropServices;

namespace ViModManager.Core;

/// <summary>
/// Optional hard links for deployed payloads. A link shares one content-addressed copy on the
/// target volume instead of writing a second set of bytes. Every failure path returns false so the
/// caller can fall back to an ordinary copy; nothing here deletes or rewrites user files.
/// </summary>
public static class PayloadLinks
{
    public static bool PlatformSupported => OperatingSystem.IsWindows();

    /// <summary>Creates <paramref name="linkPath"/> as a hard link to an existing file.</summary>
    public static bool TryCreate(string existingPath, string linkPath)
    {
        if (!PlatformSupported || !File.Exists(existingPath) || File.Exists(linkPath))
        {
            return false;
        }

        try
        {
            return CreateHardLink(linkPath, existingPath, IntPtr.Zero);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
            or PlatformNotSupportedException or DllNotFoundException or EntryPointNotFoundException)
        {
            return false;
        }
    }

    [DllImport("Kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateHardLink(
        string fileName,
        string existingFileName,
        IntPtr securityAttributes);
}
