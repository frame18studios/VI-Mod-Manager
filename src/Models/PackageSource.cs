using ViModManager.Core;

namespace ViModManager.Models;

/// <summary>
/// Read-only metadata recorded when a package arrives through a URL. It enables modpack sharing
/// and update checks without storing or re-uploading the package itself.
/// </summary>
public sealed record PackageSource(
    string Url,
    string? ETag = null,
    string? LastModified = null,
    long? Length = null,
    string? Sha256 = null)
{
    public static PackageSource From(FetchedPackage fetched) => new(
        fetched.FinalUri.ToString(),
        fetched.ETag,
        fetched.LastModified,
        fetched.Bytes,
        fetched.Sha256);
}
