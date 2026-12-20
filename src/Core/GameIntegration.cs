using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;

namespace ViModManager.Core;

public enum AsiLoadMode
{
    Probe,
    Load,
}

public sealed record GameDetection(
    bool IsGameFolder,
    string Folder,
    string HostName,
    string HostDescription,
    string? LauncherPath,
    string? GameExecutablePath,
    string Message);

public sealed record AsiLoaderStatus(
    string Folder,
    bool GameDetected,
    string HostName,
    bool LoaderPresent,
    bool LoaderMatches,
    bool ConfigPresent,
    bool ProbeMode,
    string LogPath,
    string LastRun,
    string Message);

public sealed record AsiLoaderInstallResult(
    string Folder,
    string HostName,
    string LoaderPath,
    bool ProbeMode,
    string LoaderSha256);

public sealed record AsiLoaderRemoveResult(
    string Folder,
    string HostName,
    bool LoaderRemoved,
    bool ConfigRemoved,
    IReadOnlyList<string> Kept);

/// <summary>Result of an explicit, user-confirmed game launch.</summary>
public sealed record GameLaunchResult(int ProcessId, string Executable);

/// <summary>One `.asi` file found beside the loader. Nothing is executed to list it.</summary>
public sealed record AsiPluginInfo(
    string FileName,
    bool Enabled,
    long Bytes,
    string Sha256 = "",
    DateTime LastWrite = default,
    string Description = "",
    string FileVersion = "");

/// <summary>Counts parsed from the loader's local log; no file contents are uploaded.</summary>
public sealed record AsiLogSummary(
    int Loaded,
    int Failed,
    string LastFinished,
    IReadOnlyList<string> Failures);

/// <summary>The loader's INI values, clamped to their documented ranges.</summary>
public sealed record AsiConfig(bool Loading, bool ExplicitProbe, bool SafeMode, int DelayMs)
{
    public bool ProbeMode => !Loading || ExplicitProbe;
}

/// <summary>Read-only snapshot shown before any loader change.</summary>
public sealed record GamePreflightReport(
    bool Ready,
    string Message,
    AsiLoaderStatus Status,
    AsiConfig Config,
    IReadOnlyList<AsiPluginInfo> Plugins,
    AsiLogSummary Log,
    GameFingerprint? Fingerprint,
    bool GameChangedSinceLastSession);

/// <summary>
/// A cheap identity for the game executable. Length, write time and a capped hash detect a game
/// update without reading a multi-gigabyte executable in full.
/// </summary>
public sealed record GameFingerprint(
    string Executable,
    long Length,
    long LastWriteTicks,
    string HashPrefix)
{
    public bool DiffersFrom(GameFingerprint? other) =>
        other is null
        || Length != other.Length
        || LastWriteTicks != other.LastWriteTicks
        || !string.Equals(HashPrefix, other.HashPrefix, StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// A record of one loader session for a game folder. Written locally by the manager when it
/// changes the loader; the loader's own log supplies the last run. Nothing is uploaded.
/// </summary>
public sealed class GameSessionRecord
{
    public string Folder { get; set; } = "";
    public string HostName { get; set; } = "";
    public string Mode { get; set; } = "";
    public string At { get; set; } = "";
    public string LoaderSha256 { get; set; } = "";
    public string Detail { get; set; } = "";

    /// <summary>Executable name, length, write ticks and capped hash at the time of the change.</summary>
    public string GameExecutable { get; set; } = "";
    public long GameLength { get; set; }
    public long GameLastWriteTicks { get; set; }
    public string GameHashPrefix { get; set; } = "";
}

public sealed class GameSessionDatabase
{
    public List<GameSessionRecord> Sessions { get; set; } = new();
}

/// <summary>
/// Local session history for the ASI loader. Each install, mode change, or removal appends one
/// record (the newest 100 are kept). It is informational only; no game data is touched.
/// </summary>
public sealed class GameSessionStore
{
    private readonly JsonStore<GameSessionDatabase> _store;

    public GameSessionStore(JsonStore<GameSessionDatabase> store) => _store = store;

    public IReadOnlyList<GameSessionRecord> List() => _store.Current.Sessions;

    public GameSessionRecord? LatestFor(string folder) =>
        _store.Current.Sessions.FirstOrDefault(record =>
            string.Equals(record.Folder, Path.GetFullPath(folder), StringComparison.OrdinalIgnoreCase));

    public void Record(GameSessionRecord record)
    {
        record.At = DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture);
        _store.Update(database =>
        {
            database.Sessions.Insert(0, record);
            if (database.Sessions.Count > 100)
            {
                database.Sessions.RemoveRange(100, database.Sessions.Count - 100);
            }
        });
    }
}

/// <summary>The VIMM loader binary embedded in the app.</summary>
public static class LoaderAssets
{
    public const string ResourceName = "ViModManager.Loader.VIMM.dll";

    public static byte[] Read()
    {
        using Stream? stream = typeof(LoaderAssets).Assembly.GetManifestResourceStream(ResourceName);
        if (stream is null)
        {
            throw new PackageException(
                "The bundled VIMM loader is missing from this build. Run native/build.ps1 before building the app.");
        }

        using var memory = new MemoryStream();
        stream.CopyTo(memory);
        return memory.ToArray();
    }
}

/// <summary>
/// Detects a compatibility-layer folder and installs the VIMM ASI loader under the DLL name the
/// layer imports. The name is chosen from a known rule, not guessed: Darner imports winmm.dll and
/// loads it from the game folder. Nothing here launches the game, edits game data, or writes
/// outside the chosen folder.
/// </summary>
public sealed class GameIntegration
{
    /// <summary>Name older installs also wrote; kept so a leftover copy of ours can be removed.</summary>
    public const string LegacyLoaderFileName = "VIMM.dll";
    public const string ConfigFileName = "VIMM.ini";
    public const string LogFolderName = "VIMM";
    public const string LogFileName = "loader.log";
    public const string DarnerHostName = "winmm.dll";

    /// <summary>Config lives in the VIMM folder, not beside the DLL.</summary>
    public static string ConfigPath(string root) => Path.Combine(root, LogFolderName, ConfigFileName);

    /// <summary>Where builds before this one wrote the config; read, then migrated on install.</summary>
    public static string LegacyConfigPath(string root) => Path.Combine(root, ConfigFileName);

    public static string LogPath(string root) => Path.Combine(root, LogFolderName, LogFileName);

    private static readonly string[] ConfigKeys = { "enabled", "probe", "safe_mode", "delay_ms" };

    /// <summary>Every build of this loader exports this entry point.</summary>
    private static readonly byte[] LoaderMarker = "VIMM_LoadPlugins"u8.ToArray();

    private const long MaxLoaderBytes = 32 * 1024 * 1024;

    private readonly byte[] _loader;
    private readonly string _loaderHash;
    private readonly GameSessionStore? _sessions;

    public GameIntegration(byte[]? loaderBytes = null, GameSessionStore? sessions = null)
    {
        _loader = loaderBytes ?? LoaderAssets.Read();
        if (_loader.Length < 64 || _loader[0] != (byte)'M' || _loader[1] != (byte)'Z')
        {
            throw new PackageException("The bundled ASI loader is not a valid Windows DLL.");
        }

        _loaderHash = HashBytes(_loader);
        _sessions = sessions;
    }

    public string LoaderSha256 => _loaderHash;

    public static string HashBytes(byte[] bytes) =>
        Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    /// <summary>
    /// True when the file is this build, or an MZ/PE image carrying this loader's export, which
    /// every build of it does. An install replaces such a file (an older release included) and a
    /// remove deletes it; anything else is treated as foreign and left alone.
    /// </summary>
    private bool IsVimmLoader(string path)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.Length <= 0 || info.Length > MaxLoaderBytes)
            {
                return false;
            }

            byte[] bytes = File.ReadAllBytes(path);
            if (string.Equals(HashBytes(bytes), _loaderHash, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            if (bytes.Length < 0x40 || bytes[0] != (byte)'M' || bytes[1] != (byte)'Z')
            {
                return false;
            }

            int pe = BitConverter.ToInt32(bytes, 0x3C);
            if (pe <= 0 || pe + 4 > bytes.Length
                || bytes[pe] != (byte)'P' || bytes[pe + 1] != (byte)'E'
                || bytes[pe + 2] != 0 || bytes[pe + 3] != 0)
            {
                return false;
            }

            return bytes.AsSpan().IndexOf(LoaderMarker) >= 0;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    public GameDetection Detect(string? folder)
    {
        string root = Normalize(folder);
        if (root.Length == 0 || !Directory.Exists(root))
        {
            return new GameDetection(false, root, "", "", null, null,
                "Choose an existing game folder.");
        }

        string launcher = Path.Combine(root, "darner.exe");
        if (File.Exists(launcher))
        {
            string game = Path.Combine(root, "game_scarlett_master.exe");
            return new GameDetection(
                true,
                root,
                DarnerHostName,
                "Darner",
                launcher,
                File.Exists(game) ? game : null,
                $"Darner detected. It loads {DarnerHostName} from this folder.");
        }

        return new GameDetection(false, root, "", "", null, null,
            "No known compatibility layer here. This build recognises Darner (darner.exe); "
            + "another layer needs its own host rule before the loader can be installed.");
    }

    /// <summary>
    /// Cheap, read-only check that the game or its launcher is running. It never starts, stops or
    /// signals a process; the loader install path uses the fuller guard.
    /// </summary>
    public bool IsGameRunning(string? folder)
    {
        GameDetection detection = Detect(folder);
        if (!detection.IsGameFolder)
        {
            return false;
        }

        var names = new List<string>();
        if (!string.IsNullOrWhiteSpace(detection.LauncherPath))
        {
            names.Add(Path.GetFileNameWithoutExtension(detection.LauncherPath));
        }

        if (!string.IsNullOrWhiteSpace(detection.GameExecutablePath))
        {
            names.Add(Path.GetFileNameWithoutExtension(detection.GameExecutablePath));
        }

        foreach (string name in names.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            Process[] processes;
            try
            {
                processes = Process.GetProcessesByName(name);
            }
            catch (Exception)
            {
                continue;
            }

            try
            {
                if (processes.Length > 0)
                {
                    return true;
                }
            }
            finally
            {
                foreach (Process process in processes)
                {
                    DisposeQuietly(process);
                }
            }
        }

        return false;
    }

    private static void DisposeQuietly(Process process)
    {
        try
        {
            process.Dispose();
        }
        catch (Exception)
        {
            // Best-effort cleanup of a process snapshot.
        }
    }

    /// <summary>
    /// Starts the compatibility layer from the game folder after an explicit user confirmation.
    /// Never automatic, never elevated. Refuses while it is already running or the folder is blocked.
    /// </summary>
    public GameLaunchResult Launch(string folder)
    {
        GameDetection detection = Detect(folder);
        if (!detection.IsGameFolder)
        {
            throw new PackageException(detection.Message);
        }

        if (IsGameRunning(detection.Folder))
        {
            throw new InvalidOperationException("Darner is already running.");
        }

        TargetGuardResult guard = Preflight(detection.Folder);
        if (!guard.Allowed)
        {
            throw new PackageException(guard.Message);
        }

        string launcher = detection.LauncherPath
            ?? throw new PackageException("The compatibility layer executable was not found.");
        var start = new ProcessStartInfo
        {
            FileName = launcher,
            WorkingDirectory = detection.Folder,
            UseShellExecute = true,
        };

        using Process? process = Process.Start(start)
            ?? throw new InvalidOperationException("The compatibility layer did not start.");
        int processId = process.Id;
        RecordSession(detection.Folder, detection.HostName, "launched", "Darner started by the manager.");
        return new GameLaunchResult(processId, launcher);
    }

    /// <summary>
    /// Best-effort folder of a running game or launcher process. Read-only: it only inspects
    /// process module paths and never starts, stops or signals anything.
    /// </summary>
    public string? RunningGameFolder()
    {
        var paths = new List<string>();
        foreach (Process process in Process.GetProcesses())
        {
            try
            {
                string? path = process.MainModule?.FileName;
                if (!string.IsNullOrWhiteSpace(path))
                {
                    paths.Add(path);
                }
            }
            catch (Exception)
            {
                // Access denied or an exited process: keep looking, never signal it.
            }
            finally
            {
                process.Dispose();
            }
        }

        return RunningGameFolder(paths);
    }

    /// <summary>Pure pick from process paths, so the detection rule is testable.</summary>
    public static string? RunningGameFolder(IEnumerable<string>? processPaths)
    {
        foreach (string path in processPaths ?? Array.Empty<string>())
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                continue;
            }

            string name = Path.GetFileName(path);
            if (string.Equals(name, "darner.exe", StringComparison.OrdinalIgnoreCase)
                || string.Equals(name, "game_scarlett_master.exe", StringComparison.OrdinalIgnoreCase))
            {
                return Path.GetDirectoryName(path);
            }
        }

        return null;
    }

    /// <summary>Lists `.asi` and `.asi.disabled` files beside the loader. Nothing is loaded.</summary>
    public IReadOnlyList<AsiPluginInfo> ScanPlugins(string? folder)
    {
        GameDetection detection = Detect(folder);
        if (!detection.IsGameFolder)
        {
            return Array.Empty<AsiPluginInfo>();
        }

        var plugins = new List<AsiPluginInfo>();
        try
        {
            foreach (string path in Directory.EnumerateFiles(detection.Folder))
            {
                string name = Path.GetFileName(path);
                bool disabled = name.EndsWith(".asi.disabled", StringComparison.OrdinalIgnoreCase);
                bool enabled = name.EndsWith(".asi", StringComparison.OrdinalIgnoreCase);
                if (!disabled && !enabled)
                {
                    continue;
                }

                long bytes = 0;
                string sha = "";
                DateTime lastWrite = default;
                string description = "";
                string fileVersion = "";
                try
                {
                    var file = new FileInfo(path);
                    bytes = file.Length;
                    lastWrite = file.LastWriteTime;
                    sha = Hashing.Sha256File(path);
                    FileVersionInfo version = FileVersionInfo.GetVersionInfo(path);
                    description = version.FileDescription?.Trim() ?? "";
                    fileVersion = version.FileVersion?.Trim() ?? "";
                }
                catch (Exception exception) when (
                    exception is IOException or UnauthorizedAccessException or ArgumentException)
                {
                    // Size and hash are informational; an unreadable file is still listed by name.
                }

                plugins.Add(new AsiPluginInfo(name, !disabled, bytes, sha, lastWrite,
                    description, fileVersion));
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // A folder that cannot be enumerated has no plugin list.
        }

        return plugins
            .OrderBy(plugin => plugin.FileName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>
    /// Renames one plugin between <c>.asi</c> and <c>.asi.disabled</c>. File names only: no loader
    /// change, no code execution, and nothing is deleted. Refused while the game is running.
    /// </summary>
    public void SetPluginEnabled(string? folder, string fileName, bool enabled)
    {
        GameDetection detection = Detect(folder);
        if (!detection.IsGameFolder)
        {
            throw new PackageException(detection.Message);
        }

        string name = Path.GetFileName(fileName ?? "");
        if (name.Length == 0 || !string.Equals(name, fileName, StringComparison.Ordinal)
            || name.Contains("..", StringComparison.Ordinal))
        {
            throw new PackageException("A plugin name must be a bare file name.");
        }

        if (IsGameRunning(detection.Folder))
        {
            throw new PackageException("Close the game first: its plugins are locked while it runs.");
        }

        string baseName = name.EndsWith(".asi.disabled", StringComparison.OrdinalIgnoreCase)
            ? name[..^".disabled".Length]
            : name;
        if (!baseName.EndsWith(".asi", StringComparison.OrdinalIgnoreCase))
        {
            throw new PackageException("Only an .asi plugin can be enabled or disabled.");
        }

        string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(detection.Folder));
        string source = Path.Combine(root, name);
        string destination = Path.Combine(root, enabled ? baseName : baseName + ".disabled");
        if (!string.Equals(Path.GetDirectoryName(Path.GetFullPath(source)), root, StringComparison.OrdinalIgnoreCase))
        {
            throw new PackageException("The plugin must be directly inside the game folder.");
        }

        if (!File.Exists(source))
        {
            throw new FileNotFoundException("That plugin no longer exists: " + name);
        }

        if (string.Equals(source, destination, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        if (File.Exists(destination))
        {
            throw new PackageException("Cannot rename: " + Path.GetFileName(destination) + " already exists.");
        }

        try
        {
            File.Move(source, destination);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new PackageException("Could not rename the plugin: " + exception.Message);
        }

        RecordSession(detection.Folder, detection.HostName,
            enabled ? "plugin enabled" : "plugin disabled", Path.GetFileName(destination));
    }

    /// <summary>Counts loaded/failed lines in the loader log. Read-only and local.</summary>
    public AsiLogSummary ReadLogSummary(string? folder)
    {
        GameDetection detection = Detect(folder);
        if (!detection.IsGameFolder)
        {
            return new AsiLogSummary(0, 0, "", Array.Empty<string>());
        }

        string path = LogPath(detection.Folder);
        if (!File.Exists(path))
        {
            return new AsiLogSummary(0, 0, "", Array.Empty<string>());
        }

        int loaded = 0;
        int failed = 0;
        string finished = "";
        var failures = new List<string>();
        try
        {
            foreach (string line in ReadTailLines(path))
            {
                if (line.StartsWith("finished", StringComparison.OrdinalIgnoreCase))
                {
                    finished = line.Trim();
                }
                else if (line.Contains("loaded:", StringComparison.OrdinalIgnoreCase))
                {
                    loaded++;
                }
                else if (line.Contains("failed:", StringComparison.OrdinalIgnoreCase))
                {
                    failed++;
                    if (failures.Count < 20)
                    {
                        failures.Add(line.Trim());
                    }
                }
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // An unreadable log contributes no counts.
        }

        return new AsiLogSummary(loaded, failed, finished, failures);
    }

    /// <summary>Reads the loader INI with defaults and clamped ranges.</summary>
    public AsiConfig ReadConfig(string? folder)
    {
        GameDetection detection = Detect(folder);
        string? path = detection.IsGameFolder ? ExistingConfigPath(detection.Folder) : null;
        if (path is null)
        {
            return new AsiConfig(true, false, false, 0);
        }

        bool loading = true;
        bool probe = false;
        bool safe = false;
        int delay = 0;
        try
        {
            foreach (string raw in File.ReadLines(path))
            {
                string line = raw.Trim();
                if (line.Length == 0 || line[0] is '#' or ';' or '[')
                {
                    continue;
                }

                int equals = line.IndexOf('=');
                if (equals <= 0)
                {
                    continue;
                }

                string key = line[..equals].Trim();
                string value = line[(equals + 1)..].Trim();
                switch (key.ToLowerInvariant())
                {
                    case "enabled":
                        loading = value != "0";
                        break;
                    case "probe":
                        probe = value == "1";
                        break;
                    case "safe_mode":
                        safe = value == "1";
                        break;
                    case "delay_ms":
                        if (int.TryParse(value, out int parsed))
                        {
                            delay = Math.Clamp(parsed, 0, 60_000);
                        }
                        break;
                }
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // An unreadable config falls back to defaults; Install/SetMode will report the problem.
        }

        return new AsiConfig(loading, probe, safe, delay);
    }

    /// <summary>Writes safe_mode/delay_ms while preserving the loading mode. Refuses a foreign INI.</summary>
    public void SaveConfigSettings(string folder, bool safeMode, int delayMs)
    {
        GameDetection detection = Detect(folder);
        if (!detection.IsGameFolder)
        {
            throw new PackageException(detection.Message);
        }

        TargetGuardResult guard = Preflight(detection.Folder);
        if (!guard.Allowed)
        {
            throw new PackageException(guard.Message);
        }

        string root = detection.Folder;
        string configPath = ConfigPath(root);
        if (File.Exists(configPath) && !IsOurConfigFile(configPath))
        {
            throw new PackageException(
                $"{LogFolderName}\\{ConfigFileName} exists with settings this app did not write. Move it aside first.");
        }

        AsiConfig current = ReadConfig(root);
        WriteFullConfig(
            configPath,
            current with
            {
                SafeMode = safeMode,
                DelayMs = Math.Clamp(delayMs, 0, 60_000),
            });
        RemoveOwnLegacyConfig(LegacyConfigPath(root));
        RecordSession(root, detection.HostName, "config",
            $"safe_mode={(safeMode ? 1 : 0)} delay_ms={Math.Clamp(delayMs, 0, 60_000)}");
    }

    /// <summary>Load-order file names honored by the loader, in preference order.</summary>
    private static IEnumerable<string> LoadOrderPaths(string root)
    {
        yield return Path.Combine(root, LogFolderName, "asi-load-order.txt");
        yield return Path.Combine(root, "asi-load-order.txt");
        yield return Path.Combine(root, LogFolderName, "VIMM-asi-order.txt");
        yield return Path.Combine(root, "VIMM-asi-order.txt");
    }

    /// <summary>Reads the first existing load-order file. Comments and blank lines are dropped.</summary>
    public IReadOnlyList<string> ReadLoadOrder(string? folder)
    {
        GameDetection detection = Detect(folder);
        if (!detection.IsGameFolder)
        {
            return Array.Empty<string>();
        }

        foreach (string path in LoadOrderPaths(detection.Folder))
        {
            if (!File.Exists(path))
            {
                continue;
            }

            try
            {
                return File.ReadLines(path)
                    .Select(line => line.Trim())
                    .Where(line => line.Length > 0 && line[0] != '#' && line[0] != ';')
                    .ToList();
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                return Array.Empty<string>();
            }
        }

        return Array.Empty<string>();
    }

    /// <summary>
    /// Writes the canonical load order. Names must be bare `.asi`/`.asi.disabled` file names;
    /// a path, traversal, or duplicate is refused. Listed files that do not exist are ignored by
    /// the loader, so a pre-written order is allowed.
    /// </summary>
    public void SaveLoadOrder(string folder, IEnumerable<string> fileNames)
    {
        GameDetection detection = Detect(folder);
        if (!detection.IsGameFolder)
        {
            throw new PackageException(detection.Message);
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var clean = new List<string>();
        foreach (string raw in fileNames)
        {
            string name = raw.Trim();
            if (name.Length == 0 || name[0] is '#' or ';')
            {
                continue;
            }

            if (!string.Equals(Path.GetFileName(name), name, StringComparison.Ordinal)
                || name.Contains('/') || name.Contains('\\')
                || name.Contains("..", StringComparison.Ordinal))
            {
                throw new PackageException($"A load-order entry must be a bare file name: {name}");
            }

            if (!name.EndsWith(".asi", StringComparison.OrdinalIgnoreCase)
                && !name.EndsWith(".asi.disabled", StringComparison.OrdinalIgnoreCase))
            {
                throw new PackageException($"A load-order entry must be an .asi file: {name}");
            }

            if (seen.Add(name))
            {
                clean.Add(name);
            }
        }

        string directory = Path.Combine(detection.Folder, LogFolderName);
        Directory.CreateDirectory(directory);
        string text = "# VIMM load order: listed files first, in this order." + Environment.NewLine
            + string.Join(Environment.NewLine, clean) + Environment.NewLine;
        WriteBytesAtomic(
            Path.Combine(directory, "asi-load-order.txt"),
            System.Text.Encoding.UTF8.GetBytes(text));
        RecordSession(detection.Folder, detection.HostName, "load-order",
            $"{clean.Count} pinned file(s)");
    }

    /// <summary>Cheap executable identity for detecting a game update. Null when not detected.</summary>
    public GameFingerprint? Fingerprint(string? folder)
    {
        GameDetection detection = Detect(folder);
        if (!detection.IsGameFolder)
        {
            return null;
        }

        string? executable = detection.GameExecutablePath ?? detection.LauncherPath;
        if (string.IsNullOrWhiteSpace(executable) || !File.Exists(executable))
        {
            return null;
        }

        try
        {
            var info = new FileInfo(executable);
            const int cap = 1024 * 1024;
            using var stream = new FileStream(executable, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete);
            byte[] buffer = new byte[(int)Math.Min(cap, Math.Max(0, info.Length))];
            int total = 0;
            while (total < buffer.Length)
            {
                int read = stream.Read(buffer, total, buffer.Length - total);
                if (read <= 0)
                {
                    break;
                }

                total += read;
            }

            string hash = Convert.ToHexString(SHA256.HashData(buffer.AsSpan(0, total)))
                .ToLowerInvariant()[..16];
            return new GameFingerprint(Path.GetFileName(executable), info.Length,
                info.LastWriteTimeUtc.Ticks, hash);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>True when the executable changed since the last recorded loader session.</summary>
    public bool GameChangedSinceLastSession(string? folder)
    {
        GameDetection detection = Detect(folder);
        GameFingerprint? current = detection.IsGameFolder ? Fingerprint(detection.Folder) : null;
        GameSessionRecord? latest = detection.IsGameFolder ? _sessions?.LatestFor(detection.Folder) : null;
        if (current is null || latest is null || string.IsNullOrWhiteSpace(latest.GameExecutable))
        {
            return false;
        }

        var previous = new GameFingerprint(
            latest.GameExecutable,
            latest.GameLength,
            latest.GameLastWriteTicks,
            latest.GameHashPrefix);
        return !string.Equals(current.Executable, previous.Executable, StringComparison.OrdinalIgnoreCase)
            || current.DiffersFrom(previous);
    }

    /// <summary>Everything the Target page needs before touching the loader. Read-only.</summary>
    public GamePreflightReport PreflightReport(string? folder)
    {
        GameDetection detection = Detect(folder);
        TargetGuardResult guard = detection.IsGameFolder
            ? Preflight(detection.Folder)
            : new TargetGuardResult(false, detection.Message, Array.Empty<string>());
        AsiLoaderStatus status = Inspect(folder);
        AsiConfig config = ReadConfig(folder);
        IReadOnlyList<AsiPluginInfo> plugins = ScanPlugins(folder);
        AsiLogSummary log = ReadLogSummary(folder);
        GameFingerprint? fingerprint = detection.IsGameFolder ? Fingerprint(detection.Folder) : null;
        bool changed = detection.IsGameFolder && GameChangedSinceLastSession(detection.Folder);
        string message = guard.Allowed
            ? $"Ready · {plugins.Count} plugin(s) · {(config.SafeMode ? "safe mode" : config.ProbeMode ? "probe" : "loading")}"
            : guard.Message;
        return new GamePreflightReport(
            detection.IsGameFolder && guard.Allowed,
            message,
            status,
            config,
            plugins,
            log,
            fingerprint,
            changed);
    }

    private static string? ExistingConfigPath(string root)
    {
        string current = ConfigPath(root);
        if (File.Exists(current))
        {
            return current;
        }

        string legacy = LegacyConfigPath(root);
        return File.Exists(legacy) ? legacy : null;
    }

    private static void WriteFullConfig(string path, AsiConfig config)
    {
        string? directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        string text = "[loader]" + Environment.NewLine
            + "enabled=" + (config.Loading ? "1" : "0") + Environment.NewLine
            + "probe=" + (config.ExplicitProbe ? "1" : "0") + Environment.NewLine
            + "safe_mode=" + (config.SafeMode ? "1" : "0") + Environment.NewLine
            + "delay_ms=" + Math.Clamp(config.DelayMs, 0, 60_000) + Environment.NewLine;
        WriteBytesAtomic(path, System.Text.Encoding.UTF8.GetBytes(text));
    }

    private void RecordSession(string folder, string hostName, string mode, string detail,
        string loaderHash = "")
    {
        if (_sessions is null)
        {
            return;
        }

        GameFingerprint? fingerprint = Fingerprint(folder);
        _sessions.Record(new GameSessionRecord
        {
            Folder = Path.GetFullPath(folder),
            HostName = hostName,
            Mode = mode,
            LoaderSha256 = loaderHash,
            Detail = detail,
            GameExecutable = fingerprint?.Executable ?? "",
            GameLength = fingerprint?.Length ?? 0,
            GameLastWriteTicks = fingerprint?.LastWriteTicks ?? 0,
            GameHashPrefix = fingerprint?.HashPrefix ?? "",
        });
    }

    public AsiLoaderStatus Inspect(string? folder)
    {
        GameDetection detection = Detect(folder);
        string root = detection.Folder;
        if (root.Length == 0)
        {
            return new AsiLoaderStatus("", false, "", false, false, false, true, "", "",
                detection.Message);
        }

        string loaderPath = detection.HostName.Length == 0
            ? ""
            : Path.Combine(root, detection.HostName);
        string configPath = ConfigPath(root);
        string legacyConfigPath = LegacyConfigPath(root);

        bool loaderPresent = loaderPath.Length > 0 && File.Exists(loaderPath);
        bool loaderMatches = loaderPresent && Matches(loaderPath, _loaderHash);
        bool configPresent = File.Exists(configPath) || File.Exists(legacyConfigPath);
        bool probe = configPresent
            ? IsProbe(File.Exists(configPath) ? configPath : legacyConfigPath)
            : false;
        string logPath = LogPath(root);
        string lastRun = ReadLastRun(logPath);

        if (!detection.IsGameFolder)
        {
            return new AsiLoaderStatus(root, false, "", loaderPresent, loaderMatches,
                configPresent, probe, logPath, lastRun, detection.Message);
        }

        string message;
        if (!loaderPresent)
        {
            message = $"{detection.HostDescription} · {detection.HostName} · loader not installed";
        }
        else if (!loaderMatches)
        {
            message = IsVimmLoader(loaderPath)
                ? $"{detection.HostName} is an older build · install again to update it"
                : $"{detection.HostName} is not the VIMM loader. Remove it before reinstalling.";
        }
        else
        {
            message = $"{detection.HostDescription} · {detection.HostName} · "
                + (probe ? "probing (no .asi loaded)" : "loading .asi");
            if (lastRun.Length > 0)
            {
                message += " · " + lastRun;
            }
        }

        return new AsiLoaderStatus(root, true, detection.HostName, loaderPresent, loaderMatches,
            configPresent, probe, logPath, lastRun, message);
    }

    /// <summary>Preflight before any loader change: the folder must be safe to write and the game
    /// must not be running from it. Never kills a process.</summary>
    public TargetGuardResult Preflight(string folder)
    {
        GameDetection detection = Detect(folder);
        if (!detection.IsGameFolder)
        {
            return new TargetGuardResult(false, detection.Message, Array.Empty<string>());
        }

        string[] names = Array.Empty<string>();
        if (!string.IsNullOrWhiteSpace(detection.LauncherPath))
        {
            names = new[] { Path.GetFileName(detection.LauncherPath) };
        }

        return TargetGuard.Check(detection.Folder, runningProcessPaths: null, names);
    }

    public AsiLoaderInstallResult Install(string folder, AsiLoadMode mode)
    {
        GameDetection detection = Detect(folder);
        if (!detection.IsGameFolder)
        {
            throw new PackageException(detection.Message);
        }

        TargetGuardResult guard = Preflight(detection.Folder);
        if (!guard.Allowed)
        {
            throw new PackageException(guard.Message);
        }

        string root = detection.Folder;
        string loaderPath = Path.Combine(root, detection.HostName);
        string configPath = ConfigPath(root);
        string legacyConfigPath = LegacyConfigPath(root);

        bool loaderPresent = File.Exists(loaderPath);
        bool loaderCurrent = loaderPresent && Matches(loaderPath, _loaderHash);
        if (loaderPresent && !loaderCurrent && !IsVimmLoader(loaderPath))
        {
            throw new PackageException(
                $"{detection.HostName} already exists and is not the VIMM loader. "
                + "Remove it before installing; this app never overwrites a foreign DLL.");
        }

        if (File.Exists(configPath) && !IsOurConfigFile(configPath))
        {
            throw new PackageException(
                $"{LogFolderName}\\{ConfigFileName} exists with settings this app did not write. "
                + "Move it aside first.");
        }

        if (!loaderCurrent)
        {
            WriteBytesAtomic(loaderPath, _loader);
        }

        WriteConfig(configPath, mode);
        RemoveOwnLegacyConfig(legacyConfigPath);
        RemoveLegacyLoader(root);

        if (!Matches(loaderPath, _loaderHash))
        {
            throw new PackageException(
                $"{detection.HostName} did not match the loader after installation.");
        }

        RecordSession(root, detection.HostName,
            mode == AsiLoadMode.Probe ? "probe" : "load",
            "Loader installed.", _loaderHash);

        return new AsiLoaderInstallResult(root, detection.HostName, loaderPath,
            mode == AsiLoadMode.Probe, _loaderHash);
    }

    public void SetMode(string folder, AsiLoadMode mode)
    {
        GameDetection detection = Detect(folder);
        if (!detection.IsGameFolder)
        {
            throw new PackageException(detection.Message);
        }

        string root = detection.Folder;
        string loaderPath = Path.Combine(root, detection.HostName);
        string configPath = ConfigPath(root);

        if (!File.Exists(loaderPath) || !Matches(loaderPath, _loaderHash))
        {
            throw new PackageException(File.Exists(loaderPath) && IsVimmLoader(loaderPath)
                ? "An older VIMM loader is installed. Install again to update it, then change its mode."
                : "Install the VIMM loader before changing its mode.");
        }

        if (File.Exists(configPath) && !IsOurConfigFile(configPath))
        {
            throw new PackageException(
                $"{LogFolderName}\\{ConfigFileName} exists with settings this app did not write. "
                + "Move it aside first.");
        }

        WriteConfig(configPath, mode);
        RemoveOwnLegacyConfig(LegacyConfigPath(root));

        RecordSession(root, detection.HostName,
            mode == AsiLoadMode.Probe ? "probe" : "load",
            "Loader mode changed.");
    }

    public AsiLoaderRemoveResult Remove(string folder)
    {
        GameDetection detection = Detect(folder);
        if (!detection.IsGameFolder)
        {
            throw new PackageException(detection.Message);
        }

        TargetGuardResult guard = Preflight(detection.Folder);
        if (!guard.Allowed)
        {
            throw new PackageException(guard.Message);
        }
        string root = detection.Folder;
        string loaderPath = Path.Combine(root, detection.HostName);
        string configPath = ConfigPath(root);
        string legacyConfigPath = LegacyConfigPath(root);

        var kept = new List<string>();
        bool loaderRemoved = false;
        if (File.Exists(loaderPath))
        {
            if (IsVimmLoader(loaderPath))
            {
                File.Delete(loaderPath);
                loaderRemoved = true;
            }
            else
            {
                kept.Add(detection.HostName + " (not ours)");
            }
        }

        string legacyLoaderPath = Path.Combine(root, LegacyLoaderFileName);
        if (File.Exists(legacyLoaderPath))
        {
            if (IsVimmLoader(legacyLoaderPath))
            {
                File.Delete(legacyLoaderPath);
                loaderRemoved = true;
            }
            else
            {
                kept.Add(LegacyLoaderFileName + " (not ours)");
            }
        }

        bool configRemoved = false;
        if (File.Exists(configPath))
        {
            if (IsOurConfigFile(configPath))
            {
                File.Delete(configPath);
                configRemoved = true;
            }
            else
            {
                kept.Add(LogFolderName + "\\" + ConfigFileName + " (edited)");
            }
        }

        if (File.Exists(legacyConfigPath))
        {
            if (IsOurConfigFile(legacyConfigPath))
            {
                File.Delete(legacyConfigPath);
                configRemoved = true;
            }
            else
            {
                kept.Add(ConfigFileName + " (edited)");
            }
        }

        RecordSession(root, detection.HostName, "removed",
            loaderRemoved ? "Loader removed." : "Nothing of ours to remove.");

        return new AsiLoaderRemoveResult(root, detection.HostName, loaderRemoved, configRemoved, kept);
    }

    /// <summary>Older installs wrote a second name beside the host alias; the alias is all the
    /// loader needs now, so a leftover copy of ours is removed. A foreign file stays put.</summary>
    private void RemoveLegacyLoader(string root)
    {
        string legacyPath = Path.Combine(root, LegacyLoaderFileName);
        if (!File.Exists(legacyPath) || !IsVimmLoader(legacyPath))
        {
            return;
        }

        try
        {
            File.Delete(legacyPath);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Cleanup only; the loader is installed under the host name either way.
        }
    }

    public string ReadLogTail(string? folder, int maxLines = 40)
    {
        GameDetection detection = Detect(folder);
        if (!detection.IsGameFolder)
        {
            return "";
        }

        string path = LogPath(detection.Folder);
        if (!File.Exists(path))
        {
            return "";
        }

        try
        {
            return string.Join(Environment.NewLine,
                ReadTailLines(path).TakeLast(Math.Clamp(maxLines, 1, 200)));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return "";
        }
    }

    private static string Normalize(string? folder)
    {
        if (string.IsNullOrWhiteSpace(folder))
        {
            return "";
        }

        try
        {
            return Path.GetFullPath(folder.Trim());
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return "";
        }
    }

    private static bool Matches(string path, string expectedHash)
    {
        try
        {
            return string.Equals(Hashing.Sha256File(path), expectedHash, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static bool IsProbe(string configPath)
    {
        bool? enabled = null;
        bool probe = false;
        try
        {
            foreach (string raw in File.ReadLines(configPath))
            {
                string line = raw.Trim();
                int equals = line.IndexOf('=');
                if (equals <= 0 || line[0] is '#' or ';' or '[')
                {
                    continue;
                }

                string key = line[..equals].Trim();
                string value = line[(equals + 1)..].Trim();
                if (key.Equals("enabled", StringComparison.OrdinalIgnoreCase))
                {
                    enabled = value != "0";
                }
                else if (key.Equals("probe", StringComparison.OrdinalIgnoreCase))
                {
                    probe = value == "1";
                }
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // A config that cannot be read is reported as missing by the caller's other checks.
        }

        // Older builds wrote probe as enabled=0; newer ones can set probe=1 explicitly.
        return enabled == false || probe;
    }

    private static string ReadLastRun(string logPath)
    {
        if (!File.Exists(logPath))
        {
            return "";
        }

        try
        {
            string? last = ReadTailLines(logPath).LastOrDefault(line =>
                line.StartsWith("finished", StringComparison.OrdinalIgnoreCase));
            return last?.Trim() ?? "";
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return "";
        }
    }

    /// <summary>
    /// Streams the last <paramref name="maxBytes"/> of a log so a large file is never read in full.
    /// A partial first line is discarded. The file is opened shared, so a running game can write.
    /// </summary>
    private static IEnumerable<string> ReadTailLines(string path, int maxBytes = 1024 * 1024)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete);
        long start = Math.Max(0, stream.Length - Math.Max(1, maxBytes));
        stream.Seek(start, SeekOrigin.Begin);
        using var reader = new StreamReader(stream);
        if (start > 0)
        {
            reader.ReadLine(); // discard a line cut in half by the seek
        }

        while (reader.ReadLine() is { } line)
        {
            yield return line;
        }
    }

    private static bool IsOurConfigFile(string path)
    {
        try
        {
            return IsOurConfig(File.ReadAllText(path));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>A config written beside the DLL by an earlier build is removed once the
    /// VIMM folder copy is written; anything this app did not write is left alone.</summary>
    private static void RemoveOwnLegacyConfig(string path)
    {
        if (!File.Exists(path) || !IsOurConfigFile(path))
        {
            return;
        }

        try
        {
            File.Delete(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // The loader prefers the VIMM folder copy, so a leftover legacy file is harmless.
        }
    }

    /// <summary>Only a file with our [loader] keys is replaced or deleted; edits are left alone.</summary>
    private static bool IsOurConfig(string text)
    {
        bool inLoader = false;
        bool sawKey = false;
        foreach (string raw in text.Split('\n'))
        {
            string line = raw.Trim();
            if (line.Length == 0 || line[0] == '#' || line[0] == ';')
            {
                continue;
            }

            if (line[0] == '[')
            {
                if (!line.Equals("[loader]", StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }

                inLoader = true;
                continue;
            }

            if (!inLoader)
            {
                return false;
            }

            int equals = line.IndexOf('=');
            if (equals <= 0)
            {
                return false;
            }

            string key = line[..equals].Trim();
            if (!ConfigKeys.Contains(key, StringComparer.OrdinalIgnoreCase))
            {
                return false;
            }

            sawKey = true;
        }

        return sawKey;
    }

    private static void WriteConfig(string path, AsiLoadMode mode)
    {
        string? directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        string text = "[loader]" + Environment.NewLine
            + "enabled=" + (mode == AsiLoadMode.Load ? "1" : "0") + Environment.NewLine;
        WriteBytesAtomic(path, System.Text.Encoding.UTF8.GetBytes(text));
    }

    private static void WriteBytesAtomic(string path, byte[] bytes)
    {
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(temp, bytes);
            File.Move(temp, path, true);
        }
        finally
        {
            try
            {
                if (File.Exists(temp))
                {
                    File.Delete(temp);
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // Best-effort cleanup; the original failure is what matters.
            }
        }
    }

}
