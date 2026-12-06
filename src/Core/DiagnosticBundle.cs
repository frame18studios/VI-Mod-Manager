using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Json;
using ViModManager.Models;

namespace ViModManager.Core;

/// <summary>Result of creating a local diagnostics bundle.</summary>
public sealed record DiagnosticBundleResult(
    string Path,
    long Bytes,
    IReadOnlyList<string> Included,
    string Folder);

/// <summary>
/// Builds a local-only diagnostics bundle for support. Nothing is uploaded; no telemetry. Secrets
/// (keys, tokens, full source URLs' query strings, the OS user name) are redacted. The app data
/// root is reported but private file contents are not copied. Truly corrupt markers are listed,
/// not silently cleaned.
/// </summary>
public static class DiagnosticBundle
{
    public const string FolderName = "diagnostics";

    public static DiagnosticBundleResult Create(
        string dataDirectory,
        string appVersion,
        string? dataRoot = null,
        AppSettings? settings = null,
        ModManager? manager = null,
        string? gameFolder = null)
    {
        string root = Path.GetFullPath(dataDirectory);
        string outputDir = Path.Combine(root, FolderName);
        Directory.CreateDirectory(outputDir);

        string stamp = DateTimeOffset.Now.ToString("yyyyMMdd-HHmmss", System.Globalization.CultureInfo.InvariantCulture);
        string output = Path.Combine(outputDir, $"vimm-diagnostics-{stamp}.zip");
        var included = new List<string>();

        using var stream = new FileStream(output, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            // 1. diagnostic manifest
            string manifest = JsonSerializer.Serialize(BuildManifest(appVersion, dataRoot ?? root, settings, manager), JsonOptions);
            AddEntry(archive, "diagnostic-manifest.json", manifest);
            included.Add("diagnostic-manifest.json");

            // 2. redacted settings snapshot
            if (settings is not null)
            {
                AddEntry(archive, "settings.redacted.json", JsonSerializer.Serialize(RedactSettings(settings), JsonOptions));
                included.Add("settings.redacted.json");
            }

            // 3. safety summary
            AddEntry(archive, "safety-summary.json", JsonSerializer.Serialize(BuildSafety(root, manager), JsonOptions));
            included.Add("safety-summary.json");

            // 4. local logs (bounded). Never any package contents or keys.
            string logsDir = Path.Combine(root, "logs");
            if (Directory.Exists(logsDir))
            {
                foreach (string log in Directory.EnumerateFiles(logsDir, "*.log*", SearchOption.TopDirectoryOnly)
                             .OrderByDescending(File.GetLastWriteTimeUtc)
                             .Take(4))
                {
                    string name = "logs/" + Path.GetFileName(log);
                    string text = Redact(File.ReadAllText(log));
                    // Cap each included log so a huge file can't blow up the bundle.
                    if (text.Length > 512 * 1024)
                    {
                        text = text[^(512 * 1024)..];
                    }

                    AddEntry(archive, name, text);
                    included.Add(name);
                }
            }

            // 5. corrupt-schema markers listed, not cleaned.
            var corrupt = EnumerateCorrupt(root).ToList();
            if (corrupt.Count > 0)
            {
                AddEntry(archive, "corrupt-markers.json", JsonSerializer.Serialize(corrupt, JsonOptions));
                included.Add("corrupt-markers.json");
            }

            // 6. game-side loader evidence. Log and config only; .asi contents are never copied.
            if (!string.IsNullOrWhiteSpace(gameFolder) && Directory.Exists(gameFolder))
            {
                string vimm = Path.Combine(gameFolder, "VIMM");
                string loaderLog = Path.Combine(vimm, "loader.log");
                if (File.Exists(loaderLog))
                {
                    AddEntry(archive, "game/loader.log", Redact(ReadTailText(loaderLog, 512 * 1024)));
                    included.Add("game/loader.log");
                }

                string ini = Path.Combine(vimm, "VIMM.ini");
                if (File.Exists(ini))
                {
                    AddEntry(archive, "game/VIMM.ini", Redact(File.ReadAllText(ini)));
                    included.Add("game/VIMM.ini");
                }

                var asi = Directory.EnumerateFiles(gameFolder, "*.asi*", SearchOption.TopDirectoryOnly)
                    .Select(Path.GetFileName)
                    .Where(name => name is not null)
                    .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
                    .ToList();
                AddEntry(archive, "game/asi-files.json", JsonSerializer.Serialize(asi, JsonOptions));
                included.Add("game/asi-files.json");
            }
        }

        long bytes = new FileInfo(output).Length;
        return new DiagnosticBundleResult(output, bytes, included, outputDir);
    }

    private static object BuildManifest(string appVersion, string dataRoot, AppSettings? settings, ModManager? manager)
    {
        return new
        {
            app = "VI Mod Manager",
            appVersion,
            dataSchemaVersion = DataSchema.CurrentVersion,
            generatedAt = DateTimeOffset.UtcNow.ToString("o"),
            os = Environment.OSVersion.ToString(),
            dotnet = Environment.Version.ToString(),
            dataRoot = RedactPath(dataRoot),
            // Safety model: local-only, reversible.
            noTelemetry = true,
            noAutoUpdater = true,
            noPackageExecution = true,
            noPrivilegeEscalation = true,
            // counts only, no names/contents
            libraryCount = manager?.ListMods().Count,
            installedCount = manager?.ListMods().Count(m => m.Installed),
            settingsPresent = settings is not null,
        };
    }

    private static object BuildSafety(string root, ModManager? manager)
    {
        return new
        {
            baselines = manager?.ListBaselines().Count,
            trashItems = manager?.ListTrash().Count,
            trashBytes = manager?.ListTrash().Sum(e => e.Bytes),
            undoKind = manager?.UndoKind,
            undoLabel = manager?.UndoLabel,
            hasCorruptJournal = manager?.HasCorruptJournal,
            recoveryWarningPresent = manager?.RecoveryWarning is not null,
            corruptMarkers = EnumerateCorrupt(root).ToList(),
        };
    }

    private static IEnumerable<string> EnumerateCorrupt(string root)
    {
        if (!Directory.Exists(root))
        {
            yield break;
        }

        foreach (string file in Directory.EnumerateFiles(root, "*.corrupt-*", SearchOption.AllDirectories))
        {
            yield return RedactPath(Path.GetRelativePath(root, file));
        }
    }

    /// <summary>Reads only the last bytes of a file so a huge game log cannot bloat the bundle.</summary>
    private static string ReadTailText(string path, int maxBytes)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        long start = Math.Max(0, stream.Length - Math.Max(1, maxBytes));
        stream.Seek(start, SeekOrigin.Begin);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        if (start > 0)
        {
            reader.ReadLine(); // discard a partial first line
        }

        return reader.ReadToEnd();
    }

    private static object RedactSettings(AppSettings settings) => new    {
        // A safe subset. No secrets exist in AppSettings; source links are redacted anyway.
        themePreset = settings.ThemePreset,
        density = settings.Density,
        fontSize = settings.FontSize,
        rememberLastPage = settings.RememberLastPage,
        confirmDelete = settings.ConfirmDelete,
        confirmUnload = settings.ConfirmUnload,
        autoVerifyImport = settings.AutoVerifyImport,
        enableNewMods = settings.EnableNewMods,
        enableUpdateChecks = settings.EnableUpdateChecks,
        usePackageHardLinks = settings.UsePackageHardLinks,
        useTargetHardLinks = settings.UseTargetHardLinks,
        trashRetentionDays = settings.TrashRetentionDays,
        trashMaxItems = settings.TrashMaxItems,
        targetPath = RedactPath(settings.TargetPath),
        recentLinks = settings.RecentLinks.Select(RedactUrl).ToList(),
    };

    public static string Redact(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return text;
        }

        string redacted = text;
        string user = Environment.UserName;
        if (!string.IsNullOrWhiteSpace(user))
        {
            redacted = redacted.Replace(user, "<user>", StringComparison.OrdinalIgnoreCase);
        }

        // Redact URL query strings which can carry tokens.
        return RedactUrl(redacted);
    }

    public static string RedactUrl(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return text;
        }

        int query = text.IndexOf('?');
        return query >= 0 ? text[..query] + "?<redacted>" : text;
    }

    public static string RedactPath(string path)
    {
        if (string.IsNullOrEmpty(path))
        {
            return path;
        }

        string user = Environment.UserName;
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string redacted = path;
        if (!string.IsNullOrWhiteSpace(home))
        {
            redacted = redacted.Replace(home, "<user-home>", StringComparison.OrdinalIgnoreCase);
        }

        if (!string.IsNullOrWhiteSpace(user))
        {
            redacted = redacted.Replace(user, "<user>", StringComparison.OrdinalIgnoreCase);
        }

        return redacted;
    }

    private static void AddEntry(ZipArchive archive, string name, string content)
    {
        ZipArchiveEntry entry = archive.CreateEntry(name);
        using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false));
        writer.Write(content);
    }

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };
}
