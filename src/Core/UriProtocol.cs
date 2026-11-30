using System;
using System.Collections.Generic;
using System.IO;
using Microsoft.Win32;

namespace ViModManager.Core;

/// <summary>
/// Windows <c>vmm://install?url=https://...</c> handler. Registration is per-user and opt-in;
/// the only accepted payload is an HTTPS download link that the existing importer already
/// validates. Cross-process requests are handed to the running instance through small text files
/// in the data root, so no socket, pipe or second window is needed.
/// </summary>
public static class UriProtocol
{
    public const string Scheme = "vmm";
    public const string InstallHost = "install";
    public const string Example = "vmm://install?url=https%3A%2F%2Fexample.com%2Fmod.zip";

    private const string RegistryPath = @"Software\Classes\vmm";
    private const string RequestPrefix = "vimm-link-";

    public static bool TryParseInstall(IEnumerable<string>? args, out string? url)
    {
        url = null;
        if (args is null)
        {
            return false;
        }

        foreach (string raw in args)
        {
            if (string.IsNullOrWhiteSpace(raw)
                || !Uri.TryCreate(raw.Trim(), UriKind.Absolute, out Uri? uri)
                || !string.Equals(uri.Scheme, Scheme, StringComparison.OrdinalIgnoreCase)
                || !string.Equals(uri.Host, InstallHost, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            try
            {
                string? candidate = ParseQuery(uri.Query).GetValueOrDefault("url");
                if (candidate is null)
                {
                    continue;
                }

                url = PackageFetcher.ValidateUrl(candidate).ToString();
                return true;
            }
            catch (Exception exception) when (exception is PackageException or UriFormatException)
            {
                return false;
            }
        }

        return false;
    }

    public static bool IsRegistered()
    {
        if (!OperatingSystem.IsWindows())
        {
            return false;
        }

        try
        {
            using RegistryKey? command = Registry.CurrentUser.OpenSubKey(RegistryPath + @"\shell\open\command");
            string? registered = command?.GetValue(null) as string;
            string executable = ExecutablePath;
            return registered is not null
                && registered.Contains(executable, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception exception) when (exception is ArgumentException or IOException
            or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return false;
        }
    }

    public static void Register()
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("vmm:// links are only supported on Windows.");
        }

        string executable = ExecutablePath;
        if (!File.Exists(executable))
        {
            throw new FileNotFoundException("The running executable could not be located.", executable);
        }

        using RegistryKey root = Registry.CurrentUser.CreateSubKey(RegistryPath)
            ?? throw new IOException("Windows refused to create the vmm:// registration.");
        root.SetValue(null, "URL:VI Mod Manager");
        root.SetValue("URL Protocol", "");

        using RegistryKey command = root.CreateSubKey(@"shell\open\command")
            ?? throw new IOException("Windows refused to create the vmm:// open command.");
        command.SetValue(null, $"\"{executable}\" \"%1\"");
    }

    public static void Unregister()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        try
        {
            Registry.CurrentUser.DeleteSubKeyTree(RegistryPath, throwOnMissingSubKey: false);
        }
        catch (Exception exception) when (exception is UnauthorizedAccessException
            or System.Security.SecurityException)
        {
            throw new IOException("Windows refused to remove the vmm:// registration.", exception);
        }
    }

    public static string QueueRequest(string url, string? root = null)
    {
        string validated = PackageFetcher.ValidateUrl(url).ToString();
        string directory = RequestDirectory(root);
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, RequestPrefix + Guid.NewGuid().ToString("N") + ".txt");
        File.WriteAllText(path, validated);
        return path;
    }

    public static bool HasPendingRequest(string? root = null)
    {
        string directory = RequestDirectory(root);
        return Directory.Exists(directory)
            && Directory.GetFiles(directory, RequestPrefix + "*.txt").Length > 0;
    }

    public static IReadOnlyList<string> TakePending(string? root = null)
    {
        var pending = new List<string>();
        string directory = RequestDirectory(root);
        if (!Directory.Exists(directory))
        {
            return pending;
        }

        foreach (string path in Directory.GetFiles(directory, RequestPrefix + "*.txt"))
        {
            try
            {
                string text = File.ReadAllText(path).Trim();
                if (text.Length > 0)
                {
                    pending.Add(PackageFetcher.ValidateUrl(text).ToString());
                }
            }
            catch (Exception exception) when (exception is PackageException or IOException
                or UnauthorizedAccessException or System.Security.SecurityException)
            {
                // A partial or foreign request file is discarded; it cannot reach the importer.
            }
            finally
            {
                try
                {
                    File.Delete(path);
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    // A locked request file will be retried on the next scan.
                }
            }
        }

        return pending;
    }

    public static string RequestDirectory(string? root = null) =>
        Path.Combine(AppServices.ResolveRoot(root), "data");

    private static string ExecutablePath =>
        Environment.ProcessPath
        ?? throw new IOException("The running executable could not be located.");

    private static Dictionary<string, string> ParseQuery(string query)
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        string text = query.TrimStart('?');
        if (text.Length == 0)
        {
            return values;
        }

        foreach (string pair in text.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            int split = pair.IndexOf('=');
            string key = split < 0 ? pair : pair[..split];
            string value = split < 0 ? "" : pair[(split + 1)..];
            key = Uri.UnescapeDataString(key.Replace('+', ' '));
            value = Uri.UnescapeDataString(value.Replace('+', ' '));
            if (key.Length > 0 && !values.ContainsKey(key))
            {
                values[key] = value;
            }
        }

        return values;
    }
}
