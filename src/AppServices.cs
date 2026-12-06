using System;
using System.IO;
using ViModManager.Core;
using ViModManager.Models;
using ViModManager.ViewModels;

namespace ViModManager;

public sealed class AppServices
{
    public string Root { get; }
    public string DataDir { get; }
    public string ModsDir { get; }
    public string BackupsDir { get; }
    public string AdaptersDir { get; }

    public JsonStore<AppSettings> Settings { get; }
    public JsonStore<ModDatabase> Mods { get; }
    public JsonStore<HistoryDatabase> History { get; }
    public JsonStore<ProfileDatabase> Profiles { get; }
    public JsonStore<ScriptSetDatabase> ScriptSets { get; }
    public ModManager Manager { get; }
    public TargetFolder Targets { get; } = new();
    public WorkspaceServices Workspace { get; }
    public MainViewModel ViewModel { get; }

    public AppServices(string? root = null, bool pruneTrash = true)
    {
        Root = ResolveRoot(root);
        DataDir = Path.Combine(Root, "data");
        ModsDir = Path.Combine(Root, "mods");
        BackupsDir = Path.Combine(Root, "backups");
        AdaptersDir = Path.Combine(DataDir, "adapters");

        // This must happen before the first directory or store write. A root from a newer build
        // stays byte-for-byte untouched so the user can reopen it with the matching version.
        DataSchema.EnsureSupported(DataDir);

        Directory.CreateDirectory(DataDir);
        Directory.CreateDirectory(ModsDir);
        Directory.CreateDirectory(BackupsDir);
        Directory.CreateDirectory(AdaptersDir);

        Settings = new JsonStore<AppSettings>(Path.Combine(DataDir, "settings.json"));
        Settings.Current.Normalize();
        Mods = new JsonStore<ModDatabase>(Path.Combine(DataDir, "mods.json"));
        History = new JsonStore<HistoryDatabase>(Path.Combine(DataDir, "history.json"));
        Profiles = new JsonStore<ProfileDatabase>(Path.Combine(DataDir, "profiles.json"));
        ScriptSets = new JsonStore<ScriptSetDatabase>(Path.Combine(DataDir, "script-sets.json"));
        Manager = new ModManager(Mods, History, ModsDir, BackupsDir, Profiles, ScriptSets);
        Manager.UseTargetHardLinks = Settings.Current.UseTargetHardLinks;
        if (pruneTrash)
        {
            Manager.PruneTrash(Settings.Current.TrashRetentionDays, Settings.Current.TrashMaxItems);
        }
        Workspace = new WorkspaceServices(
            Manager,
            new TargetAdapterRegistry(Targets),
            AdaptersDir,
            Settings.Current,
            new GameSessionStore(new JsonStore<GameSessionDatabase>(Path.Combine(DataDir, "game-sessions.json"))),
            new GameBuildStore(new JsonStore<GameBuildDatabase>(Path.Combine(DataDir, "game-builds.json"))));
        ViewModel = new MainViewModel(Workspace);
    }

    /// <summary>
    /// The app's own files live in a VIMM folder beside the executable, so a portable copy
    /// dropped into a game folder never writes data, mods, or backups into the game itself.
    /// A pre-existing data root beside the executable keeps its old layout so no library is
    /// orphaned; explicit roots and environment overrides are used as given.
    /// </summary>
    public static string ResolveRoot(string? root = null, string? baseDirectory = null)
    {
        if (!string.IsNullOrWhiteSpace(root))
        {
            return Path.GetFullPath(root);
        }

        string? fromEnvironment = Environment.GetEnvironmentVariable("VMM_DATA_ROOT");
        if (string.IsNullOrWhiteSpace(fromEnvironment))
        {
            fromEnvironment = Environment.GetEnvironmentVariable("VIMM_DATA_ROOT");
        }

        if (!string.IsNullOrWhiteSpace(fromEnvironment))
        {
            return Path.GetFullPath(fromEnvironment);
        }

        string basePath = Path.GetFullPath(baseDirectory ?? AppContext.BaseDirectory);
        string appFolder = Path.Combine(basePath, "VIMM");
        bool legacyRoot = File.Exists(Path.Combine(basePath, "data", "mods.json"));
        bool appRoot = File.Exists(Path.Combine(appFolder, "data", "mods.json"));
        return legacyRoot && !appRoot ? basePath : appFolder;
    }
}
