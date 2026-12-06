using System;
using System.IO;
using System.Security.Cryptography.X509Certificates;

namespace ViModManager.Core;

/// <summary>
/// Signing status and verification. VI Mod Manager **never signs** with a private key and never
/// stores one. Producing a signed artifact is an external build step; this class can *verify* an
/// already-signed file (Windows Authenticode on a PE file) and otherwise reports unsigned. No
/// network and no signing service are used.
/// </summary>
public static class ReleaseSigning
{
    public const string UnsignedStatus = "Unsigned — cryptographic signing requires an external signer";
    public const string SignPathPendingStatus = "SignPath application pending — builds are unsigned";

    /// <summary>Current build signing status surfaced to users.</summary>
    public static string BuildSigningStatus => SignPathPendingStatus;

    /// <summary>
    /// Best-effort check that a Windows PE file carries an Authenticode signature. Returns false
    /// for non-PE files, unsigned files, or non-Windows runtimes. Does not validate a trust chain
    /// or revocation; pair with checksum verification and, for releases, an external signed build.
    /// </summary>
    public static bool IsAuthenticodeSigned(string path)
    {
        try
        {
            string full = Path.GetFullPath(path);
            if (!File.Exists(full) || !OperatingSystem.IsWindows())
            {
                return false;
            }

            // CreateFromSignedFile throws if there is no signature. A warning on obsolete API
            // usage here is preferable to pulling in a full certificate-loading pipeline.
#pragma warning disable SYSLIB0057
            using X509Certificate cert = X509Certificate.CreateFromSignedFile(full);
#pragma warning restore SYSLIB0057
            return cert is not null && !string.IsNullOrWhiteSpace(cert.Subject);
        }
        catch (Exception exception) when (
            exception is System.Security.Cryptography.CryptographicException
                or IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            return false;
        }
    }
}
