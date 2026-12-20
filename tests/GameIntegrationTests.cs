using System;
using System.IO;
using System.Linq;
using ViModManager.Core;
using Xunit;

namespace ViModManager.Tests;

public sealed class GameIntegrationTests : IDisposable
{
    private readonly string _root;
    private readonly byte[] _loader = "MZ"u8.ToArray()
        .Concat(Enumerable.Repeat((byte)0x5A, 200))
        .ToArray();

    public GameIntegrationTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "vimm-game-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_root))
            {
                Directory.Delete(_root, true);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // best-effort cleanup
        }
    }

    private string MakeDarnerFolder()
    {
        string folder = Path.Combine(_root, "game-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        File.WriteAllBytes(Path.Combine(folder, "darner.exe"), Array.Empty<byte>());
        File.WriteAllBytes(Path.Combine(folder, "game_scarlett_master.exe"), Array.Empty<byte>());
        return folder;
    }

    /// <summary>A stand-in loader image: an MZ/PE header and, unless suppressed, the
    /// VIMM_LoadPlugins export name that identifies a loader this project built.</summary>
    private static byte[] LoaderImage(byte fill, bool marker = true)
    {
        byte[] bytes = new byte[512];
        Array.Fill(bytes, fill);
        bytes[0] = (byte)'M';
        bytes[1] = (byte)'Z';
        BitConverter.GetBytes(0x80).CopyTo(bytes, 0x3C);
        bytes[0x80] = (byte)'P';
        bytes[0x81] = (byte)'E';
        bytes[0x82] = 0;
        bytes[0x83] = 0;
        if (marker)
        {
            "VIMM_LoadPlugins"u8.ToArray().CopyTo(bytes, 0x100);
        }

        return bytes;
    }

    [Fact]
    public void DetectsDarnerAndChoosesWinmm()
    {
        string folder = MakeDarnerFolder();
        var game = new GameIntegration(_loader);

        GameDetection detection = game.Detect(folder);

        Assert.True(detection.IsGameFolder);
        Assert.Equal("winmm.dll", detection.HostName);
        Assert.Equal("Darner", detection.HostDescription);
        Assert.NotNull(detection.LauncherPath);
        Assert.NotNull(detection.GameExecutablePath);
    }

    [Fact]
    public void UnknownFolderIsNotAnInstallTarget()
    {
        var game = new GameIntegration(_loader);
        GameDetection detection = game.Detect(_root);

        Assert.False(detection.IsGameFolder);
        Assert.Throws<PackageException>(() => game.Install(_root, AsiLoadMode.Probe));
    }

    [Fact]
    public void AnyFolderWithAnExecutableCanBeTheGameFolder()
    {
        string folder = Path.Combine(_root, "generic-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        File.WriteAllBytes(Path.Combine(folder, "whatever.exe"), Array.Empty<byte>());

        var game = new GameIntegration(_loader);

        GameDetection detection = game.Detect(folder);

        Assert.True(detection.IsGameFolder);
        Assert.EndsWith("whatever.exe", detection.LauncherPath);
        Assert.False(string.IsNullOrWhiteSpace(detection.HostName));
    }

    [Fact]
    public void DetectHostNamePrefersAnExistingLoaderUnderAnotherHost()
    {
        string folder = Path.Combine(_root, "host-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        File.WriteAllBytes(Path.Combine(folder, "dinput8.dll"), _loader);

        var game = new GameIntegration(_loader);

        Assert.Equal("dinput8.dll", game.DetectHostName(folder));
    }

    [Fact]
    public void InspectFindsTheLoaderUnderAnotherKnownHost()
    {
        string folder = MakeDarnerFolder();
        File.WriteAllBytes(Path.Combine(folder, "dinput8.dll"), _loader);

        var game = new GameIntegration(_loader);
        AsiLoaderStatus status = game.Inspect(folder);

        Assert.True(status.LoaderPresent);
        Assert.True(status.LoaderMatches);
        Assert.Equal("dinput8.dll", status.HostName);
    }

    [Fact]
    public void InstallWritesOnlyTheHostLoaderAndProbeConfig()
    {
        string folder = MakeDarnerFolder();
        var game = new GameIntegration(_loader);

        AsiLoaderInstallResult result = game.Install(folder, AsiLoadMode.Probe);

        Assert.Equal("winmm.dll", result.HostName);
        Assert.Equal(Path.Combine(folder, "winmm.dll"), result.LoaderPath);
        Assert.True(File.Exists(Path.Combine(folder, "winmm.dll")));
        Assert.False(File.Exists(Path.Combine(folder, "VIMM.dll")));
        Assert.Equal(GameIntegration.HashBytes(_loader), Hashing.Sha256File(Path.Combine(folder, "winmm.dll")));
        Assert.Contains("enabled=0", File.ReadAllText(Path.Combine(folder, "VIMM", "VIMM.ini")));
        Assert.False(File.Exists(Path.Combine(folder, "VIMM.ini")));

        AsiLoaderStatus status = game.Inspect(folder);
        Assert.True(status.LoaderMatches);
        Assert.True(status.ProbeMode);
        Assert.Contains("probing", status.Message);
    }

    [Fact]
    public void ModeCanSwitchBetweenProbeAndLoad()
    {
        string folder = MakeDarnerFolder();
        var game = new GameIntegration(_loader);
        game.Install(folder, AsiLoadMode.Probe);

        game.SetMode(folder, AsiLoadMode.Load);

        AsiLoaderStatus status = game.Inspect(folder);
        Assert.False(status.ProbeMode);
        Assert.Contains("enabled=1", File.ReadAllText(Path.Combine(folder, "VIMM", "VIMM.ini")));
    }

    [Fact]
    public void InstallIsIdempotent()
    {
        string folder = MakeDarnerFolder();
        var game = new GameIntegration(_loader);

        game.Install(folder, AsiLoadMode.Probe);
        string first = Hashing.Sha256File(Path.Combine(folder, "winmm.dll"));
        AsiLoaderInstallResult second = game.Install(folder, AsiLoadMode.Load);

        Assert.Equal(first, Hashing.Sha256File(Path.Combine(folder, "winmm.dll")));
        Assert.False(second.ProbeMode);
    }

    [Fact]
    public void ForeignHostDllIsNeverOverwritten()
    {
        string folder = MakeDarnerFolder();
        File.WriteAllText(Path.Combine(folder, "winmm.dll"), "not ours");
        var game = new GameIntegration(_loader);

        PackageException error = Assert.Throws<PackageException>(
            () => game.Install(folder, AsiLoadMode.Probe));

        Assert.Contains("already exists", error.Message);
        Assert.Equal("not ours", File.ReadAllText(Path.Combine(folder, "winmm.dll")));
        Assert.False(File.Exists(Path.Combine(folder, "VIMM.dll")));
    }

    [Fact]
    public void ForeignConfigIsNeverOverwritten()
    {
        string folder = MakeDarnerFolder();
        Directory.CreateDirectory(Path.Combine(folder, "VIMM"));
        File.WriteAllText(Path.Combine(folder, "VIMM", "VIMM.ini"), "[other]\nkey=1\n");
        var game = new GameIntegration(_loader);

        Assert.Throws<PackageException>(() => game.Install(folder, AsiLoadMode.Probe));
        Assert.False(File.Exists(Path.Combine(folder, "winmm.dll")));
        Assert.Equal("[other]\nkey=1\n",
            File.ReadAllText(Path.Combine(folder, "VIMM", "VIMM.ini")));
    }

    [Fact]
    public void ForeignLegacyConfigBesideTheDllIsLeftAlone()
    {
        string folder = MakeDarnerFolder();
        File.WriteAllText(Path.Combine(folder, "VIMM.ini"), "[other]\nkey=1\n");
        var game = new GameIntegration(_loader);

        game.Install(folder, AsiLoadMode.Probe);

        Assert.True(File.Exists(Path.Combine(folder, "winmm.dll")));
        Assert.True(File.Exists(Path.Combine(folder, "VIMM", "VIMM.ini")));
        Assert.Equal("[other]\nkey=1\n", File.ReadAllText(Path.Combine(folder, "VIMM.ini")));
    }

    [Fact]
    public void InstallMigratesAConfigWrittenBesideTheDll()
    {
        string folder = MakeDarnerFolder();
        var game = new GameIntegration(_loader);
        game.Install(folder, AsiLoadMode.Probe);

        // A build before this one kept the config beside the DLL.
        File.Move(Path.Combine(folder, "VIMM", "VIMM.ini"), Path.Combine(folder, "VIMM.ini"));

        AsiLoaderStatus before = game.Inspect(folder);
        Assert.True(before.ConfigPresent);
        Assert.True(before.ProbeMode);

        game.SetMode(folder, AsiLoadMode.Load);

        Assert.False(File.Exists(Path.Combine(folder, "VIMM.ini")));
        Assert.Contains("enabled=1", File.ReadAllText(Path.Combine(folder, "VIMM", "VIMM.ini")));
    }

    [Fact]
    public void RemoveDeletesOnlyTheFilesItInstalled()
    {
        string folder = MakeDarnerFolder();
        var game = new GameIntegration(_loader);
        game.Install(folder, AsiLoadMode.Probe);

        string script = Path.Combine(folder, "probe.asi");
        File.WriteAllText(script, "user script");
        Directory.CreateDirectory(Path.Combine(folder, "VIMM"));
        string log = Path.Combine(folder, "VIMM", "loader.log");
        File.WriteAllText(log, "finished: 0 of 0 loaded");

        AsiLoaderRemoveResult result = game.Remove(folder);

        Assert.True(result.LoaderRemoved);
        Assert.True(result.ConfigRemoved);
        Assert.False(File.Exists(Path.Combine(folder, "VIMM.dll")));
        Assert.False(File.Exists(Path.Combine(folder, "winmm.dll")));
        Assert.False(File.Exists(Path.Combine(folder, "VIMM", "VIMM.ini")));
        Assert.True(File.Exists(script));
        Assert.True(File.Exists(log));
    }

    [Fact]
    public void ChangedLoaderIsReportedAndKeptOnRemove()
    {
        string folder = MakeDarnerFolder();
        var game = new GameIntegration(_loader);
        game.Install(folder, AsiLoadMode.Probe);

        File.WriteAllText(Path.Combine(folder, "winmm.dll"), "changed outside the app");

        AsiLoaderStatus status = game.Inspect(folder);
        Assert.False(status.LoaderMatches);

        AsiLoaderRemoveResult result = game.Remove(folder);
        Assert.False(result.LoaderRemoved);
        Assert.Contains(result.Kept, entry => entry.StartsWith("winmm.dll"));
        Assert.True(File.Exists(Path.Combine(folder, "winmm.dll")));
    }

    [Fact]
    public void InstallReplacesAnOlderVimmLoader()
    {
        string folder = MakeDarnerFolder();
        byte[] older = LoaderImage(0x5A);
        byte[] newer = LoaderImage(0x6B);
        new GameIntegration(older).Install(folder, AsiLoadMode.Probe);

        var game = new GameIntegration(newer);
        AsiLoaderStatus before = game.Inspect(folder);
        Assert.False(before.LoaderMatches);
        Assert.Contains("older build", before.Message);

        game.Install(folder, AsiLoadMode.Load);

        Assert.Equal(GameIntegration.HashBytes(newer), Hashing.Sha256File(Path.Combine(folder, "winmm.dll")));

        AsiLoaderStatus after = game.Inspect(folder);
        Assert.True(after.LoaderMatches);
        Assert.False(after.ProbeMode);
    }

    [Fact]
    public void RemoveDeletesAnOlderVimmLoader()
    {
        string folder = MakeDarnerFolder();
        new GameIntegration(LoaderImage(0x5A)).Install(folder, AsiLoadMode.Probe);

        AsiLoaderRemoveResult result = new GameIntegration(LoaderImage(0x6B)).Remove(folder);

        Assert.True(result.LoaderRemoved);
        Assert.True(result.ConfigRemoved);
        Assert.False(File.Exists(Path.Combine(folder, "VIMM.dll")));
        Assert.False(File.Exists(Path.Combine(folder, "winmm.dll")));
    }

    [Fact]
    public void ForeignPeWithoutTheLoaderExportIsNeverOverwritten()
    {
        string folder = MakeDarnerFolder();
        File.WriteAllBytes(Path.Combine(folder, "winmm.dll"), LoaderImage(0x5A, marker: false));
        var game = new GameIntegration(LoaderImage(0x6B));

        Assert.Throws<PackageException>(() => game.Install(folder, AsiLoadMode.Probe));

        Assert.Equal(GameIntegration.HashBytes(LoaderImage(0x5A, marker: false)),
            Hashing.Sha256File(Path.Combine(folder, "winmm.dll")));
    }

    [Fact]
    public void BundledLoaderIsEmbeddedAndLooksLikeADll()
    {
        byte[] bytes = LoaderAssets.Read();

        Assert.True(bytes.Length > 10_000);
        Assert.Equal((byte)'M', bytes[0]);
        Assert.Equal((byte)'Z', bytes[1]);
    }

    [Fact]
    public void BundledLoaderInstallsAndReportsInstalled()
    {
        string folder = MakeDarnerFolder();
        var game = new GameIntegration();

        AsiLoaderInstallResult result = game.Install(folder, AsiLoadMode.Probe);
        AsiLoaderStatus status = game.Inspect(folder);

        Assert.Equal(GameIntegration.HashBytes(LoaderAssets.Read()), result.LoaderSha256);
        Assert.True(status.LoaderPresent);
        Assert.True(status.LoaderMatches);
        Assert.True(status.ProbeMode);
        Assert.Equal("winmm.dll", Path.GetFileName(result.LoaderPath));
    }

    [Fact]
    public void InstallRemovesALegacyVimmDllItWrote()
    {
        string folder = MakeDarnerFolder();
        byte[] legacy = LoaderImage(0x5A);
        File.WriteAllBytes(Path.Combine(folder, "VIMM.dll"), legacy);
        File.WriteAllBytes(Path.Combine(folder, "winmm.dll"), legacy);
        byte[] newer = LoaderImage(0x6B);

        new GameIntegration(newer).Install(folder, AsiLoadMode.Probe);

        Assert.False(File.Exists(Path.Combine(folder, "VIMM.dll")));
        Assert.Equal(GameIntegration.HashBytes(newer),
            Hashing.Sha256File(Path.Combine(folder, "winmm.dll")));
    }

    [Fact]
    public void InstallLeavesAForeignVimmDllAlone()
    {
        string folder = MakeDarnerFolder();
        File.WriteAllText(Path.Combine(folder, "VIMM.dll"), "someone else's file");
        byte[] newer = LoaderImage(0x6B);

        new GameIntegration(newer).Install(folder, AsiLoadMode.Probe);

        Assert.Equal("someone else's file", File.ReadAllText(Path.Combine(folder, "VIMM.dll")));
        Assert.Equal(GameIntegration.HashBytes(newer),
            Hashing.Sha256File(Path.Combine(folder, "winmm.dll")));
    }

    [Fact]
    public void RemoveDeletesALegacyVimmDll()
    {
        string folder = MakeDarnerFolder();
        byte[] legacy = LoaderImage(0x5A);
        File.WriteAllBytes(Path.Combine(folder, "VIMM.dll"), legacy);
        File.WriteAllBytes(Path.Combine(folder, "winmm.dll"), legacy);

        AsiLoaderRemoveResult result = new GameIntegration(LoaderImage(0x6B)).Remove(folder);

        Assert.True(result.LoaderRemoved);
        Assert.False(File.Exists(Path.Combine(folder, "VIMM.dll")));
        Assert.False(File.Exists(Path.Combine(folder, "winmm.dll")));
    }

    [Fact]
    public void InstallRecordsASessionAndModeChange()
    {
        string folder = MakeDarnerFolder();
        string data = Path.Combine(_root, "data");
        Directory.CreateDirectory(data);
        var sessions = new GameSessionStore(
            new JsonStore<GameSessionDatabase>(Path.Combine(data, "game-sessions.json")));
        var game = new GameIntegration(LoaderImage(0x6B), sessions);

        game.Install(folder, AsiLoadMode.Probe);
        game.SetMode(folder, AsiLoadMode.Load);

        var records = sessions.List();
        Assert.Equal(2, records.Count);
        Assert.Equal("load", records[0].Mode);
        Assert.Equal("probe", records[1].Mode);
        Assert.Equal(Path.GetFullPath(folder), records[0].Folder);
        Assert.NotNull(sessions.LatestFor(folder));
    }

    [Fact]
    public void TargetGuardBlocksAProcessRunningByConfiguredName()
    {
        string? processPath = Environment.ProcessPath;
        Assert.NotNull(processPath);
        string name = Path.GetFileName(processPath);

        string folder = MakeDarnerFolder();
        TargetGuardResult result = TargetGuard.Check(
            folder,
            runningProcessPaths: Array.Empty<string>(),
            extraProcessNames: new[] { name });

        Assert.False(result.Allowed);
        Assert.Contains(result.Processes, p => string.Equals(p, name, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void ScanPluginsListsEnabledAndDisabledFiles()
    {
        string folder = MakeDarnerFolder();
        File.WriteAllText(Path.Combine(folder, "a.asi"), "x");
        File.WriteAllText(Path.Combine(folder, "b.asi.disabled"), "y");
        File.WriteAllText(Path.Combine(folder, "not-a-plugin.dll"), "z");

        var plugins = new GameIntegration(LoaderImage(0x6B)).ScanPlugins(folder);

        Assert.Equal(2, plugins.Count);
        Assert.Contains(plugins, p => p.FileName == "a.asi" && p.Enabled);
        Assert.Contains(plugins, p => p.FileName == "b.asi.disabled" && !p.Enabled);
    }

    [Fact]
    public void SetPluginEnabledRenamesOnlyThePluginFile()
    {
        string folder = MakeDarnerFolder();
        string plugin = Path.Combine(folder, "a.asi");
        File.WriteAllText(plugin, "x");

        var game = new GameIntegration(LoaderImage(0x6B));
        game.SetPluginEnabled(folder, "a.asi", false);

        Assert.False(File.Exists(plugin));
        Assert.True(File.Exists(plugin + ".disabled"));
        Assert.Equal("x", File.ReadAllText(plugin + ".disabled"));

        game.SetPluginEnabled(folder, "a.asi.disabled", true);
        Assert.True(File.Exists(plugin));
        Assert.False(File.Exists(plugin + ".disabled"));
    }

    [Fact]
    public void RunningGameFolderComesFromALauncherOrGameProcess()
    {
        Assert.Equal(@"C:\Games\Install", GameIntegration.RunningGameFolder(new[]
        {
            @"C:\Windows\explorer.exe",
            @"C:\Games\Install\darner.exe",
        }));
        Assert.Equal(@"C:\Games\Install\darner.exe", GameIntegration.RunningGameExecutable(new[]
        {
            @"C:\Windows\explorer.exe",
            @"C:\Games\Install\darner.exe",
        }));
        Assert.Equal(@"D:\Port\Game", GameIntegration.RunningGameFolder(new[]
        {
            @"D:\Port\Game\game_scarlett_master.exe",
        }));
        Assert.Null(GameIntegration.RunningGameFolder(new[] { @"C:\Windows\explorer.exe" }));
        Assert.Null(GameIntegration.RunningGameFolder(null));
    }

    [Fact]
    public void SetPluginEnabledRefusesTraversalCollisionsAndNonPlugins()
    {
        string folder = MakeDarnerFolder();
        File.WriteAllText(Path.Combine(folder, "a.asi"), "x");
        File.WriteAllText(Path.Combine(folder, "a.asi.disabled"), "y");
        File.WriteAllText(Path.Combine(folder, "notes.txt"), "z");

        var game = new GameIntegration(LoaderImage(0x6B));
        Assert.Throws<PackageException>(() => game.SetPluginEnabled(folder, "..\\evil.asi", false));
        Assert.Throws<PackageException>(() => game.SetPluginEnabled(folder, "a.asi", false));
        Assert.Throws<PackageException>(() => game.SetPluginEnabled(folder, "notes.txt", false));
    }

    [Fact]
    public void ScanPluginsIncludesModsSubfolderAndManifest()
    {
        string folder = MakeDarnerFolder();
        string mods = Path.Combine(folder, "mods");
        Directory.CreateDirectory(mods);
        File.WriteAllText(Path.Combine(mods, "Thing.asi"), "x");
        File.WriteAllText(Path.Combine(mods, "Thing.manifest.ini"),
            "; comment\nname = Thing\nmin_hook = 0.27\n");
        File.WriteAllText(Path.Combine(folder, "root.asi"), "y");

        var plugins = new GameIntegration(LoaderImage(0x6B)).ScanPlugins(folder);

        Assert.Contains(plugins, p => p.FileName == "root.asi" && p.Folder == "");
        Assert.Single(plugins, p => p.FileName == "Thing.asi");
        AsiPluginInfo thing = plugins.First(p => p.FileName == "Thing.asi");
        Assert.Equal("mods", thing.Folder);
        Assert.Equal("mods/Thing.asi", thing.RelativePath);
        Assert.Contains("name: Thing", thing.ManifestSummary);
        Assert.Contains("min_hook: 0.27", thing.ManifestSummary);
    }

    [Fact]
    public void SetPluginEnabledWorksInTheModsFolderAndStaysInsideIt()
    {
        string folder = MakeDarnerFolder();
        string mods = Path.Combine(folder, "mods");
        Directory.CreateDirectory(mods);
        File.WriteAllText(Path.Combine(mods, "Thing.asi"), "x");

        var game = new GameIntegration(LoaderImage(0x6B));
        game.SetPluginEnabled(folder, "mods/Thing.asi", false);

        Assert.False(File.Exists(Path.Combine(mods, "Thing.asi")));
        Assert.True(File.Exists(Path.Combine(mods, "Thing.asi.disabled")));

        Assert.Throws<PackageException>(() =>
            game.SetPluginEnabled(folder, Path.Combine("..", "outside.asi"), false));
        Assert.Throws<PackageException>(() =>
            game.SetPluginEnabled(folder, "data/Thing.asi", false));
    }

    [Fact]
    public void LogSummaryCountsLoadedAndFailed()
    {
        string folder = MakeDarnerFolder();
        Directory.CreateDirectory(Path.Combine(folder, GameIntegration.LogFolderName));
        File.WriteAllLines(Path.Combine(folder, GameIntegration.LogFolderName, GameIntegration.LogFileName), new[]
        {
            "VIMM loader 1.0",
            "loaded: a.asi",
            "failed: b.asi (error 5)",
            "finished: 2 file(s)",
        });

        AsiLogSummary summary = new GameIntegration(LoaderImage(0x6B)).ReadLogSummary(folder);

        Assert.Equal(1, summary.Loaded);
        Assert.Equal(1, summary.Failed);
        Assert.Contains("finished", summary.LastFinished, StringComparison.OrdinalIgnoreCase);
        Assert.Single(summary.Failures);
    }

    [Fact]
    public void ConfigSettingsRoundTripAndRespectMode()
    {
        string folder = MakeDarnerFolder();
        var game = new GameIntegration(LoaderImage(0x6B));

        game.SaveConfigSettings(folder, safeMode: true, delayMs: 1234);
        AsiConfig config = game.ReadConfig(folder);

        Assert.True(config.SafeMode);
        Assert.Equal(1234, config.DelayMs);
        Assert.False(config.ProbeMode); // enabled=1, probe=0
        Assert.False(game.Inspect(folder).ProbeMode);
    }

    [Fact]
    public void LoadOrderRoundTripsAndRejectsUnsafeEntries()
    {
        string folder = MakeDarnerFolder();
        var game = new GameIntegration(LoaderImage(0x6B));

        game.SaveLoadOrder(folder, new[] { "02-ui.asi", "01-core.asi", "01-core.asi" });
        Assert.Equal(new[] { "02-ui.asi", "01-core.asi" }, game.ReadLoadOrder(folder));

        Assert.Throws<PackageException>(() => game.SaveLoadOrder(folder, new[] { "../evil.asi" }));
        Assert.Throws<PackageException>(() => game.SaveLoadOrder(folder, new[] { "sub/a.asi" }));
        Assert.Throws<PackageException>(() => game.SaveLoadOrder(folder, new[] { "readme.txt" }));
    }

    [Fact]
    public void FingerprintDetectsAChangedExecutable()
    {
        string folder = MakeDarnerFolder();
        string data = Path.Combine(_root, "data-fp");
        Directory.CreateDirectory(data);
        var sessions = new GameSessionStore(
            new JsonStore<GameSessionDatabase>(Path.Combine(data, "game-sessions.json")));
        var game = new GameIntegration(LoaderImage(0x6B), sessions);

        game.Install(folder, AsiLoadMode.Probe);
        Assert.False(game.GameChangedSinceLastSession(folder));

        File.WriteAllText(Path.Combine(folder, "game_scarlett_master.exe"), "updated game bytes");
        Assert.True(game.GameChangedSinceLastSession(folder));
    }

    [Fact]
    public void LogSummaryReadsOnlyTheTailOfALargeLog()
    {
        string folder = MakeDarnerFolder();
        Directory.CreateDirectory(Path.Combine(folder, GameIntegration.LogFolderName));
        string path = Path.Combine(folder, GameIntegration.LogFolderName, GameIntegration.LogFileName);
        using (var writer = new StreamWriter(path))
        {
            writer.WriteLine("loaded: ancient.asi");
            for (int i = 0; i < 120_000; i++)
            {
                writer.WriteLine("noise line " + i);
            }

            writer.WriteLine("failed: late.asi (error 5)");
            writer.WriteLine("finished: 1 file(s)");
        }

        AsiLogSummary summary = new GameIntegration(LoaderImage(0x6B)).ReadLogSummary(folder);

        Assert.Equal(0, summary.Loaded); // the old line is outside the read tail
        Assert.Equal(1, summary.Failed);
        Assert.Contains("finished", summary.LastFinished, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void CheckFolderSkipsProcessEnumerationWhileFullCheckDoesNot()
    {
        string folder = MakeDarnerFolder();
        string name = Path.GetFileName(Environment.ProcessPath!);

        Assert.False(TargetGuard.Check(folder, Array.Empty<string>(), new[] { name }).Allowed);
        Assert.True(TargetGuard.CheckFolder(folder).Allowed);
    }

    [Fact]
    public void IsGameRunningIsFalseForAnIdleFolder()
    {
        string folder = MakeDarnerFolder();
        Assert.False(new GameIntegration(LoaderImage(0x6B)).IsGameRunning(folder));
    }

    [Fact]
    public void LaunchRejectsAFolderThatIsNotAGameFolder()
    {
        var game = new GameIntegration(LoaderImage(0x6B));
        Assert.Throws<PackageException>(() => game.Launch(Path.Combine(_root, "missing")));
    }
}
