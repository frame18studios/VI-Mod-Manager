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

    public AppServices(string? root = null)
    {
        Root = ResolveRoot(root);
        DataDir = Path.Combine(Root, "data");
        ModsDir = Path.Combine(Root, "mods");
        BackupsDir = Path.Combine(Root, "backups");
        AdaptersDir = Path.Combine(DataDir, "adapters");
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
        Workspace = new WorkspaceServices(Manager, new TargetAdapterRegistry(Targets), AdaptersDir);
        ViewModel = new MainViewModel(Workspace);
    }

    public static string ResolveRoot(string? root = null) => Path.GetFullPath(
        root
        ?? Environment.GetEnvironmentVariable("VMM_DATA_ROOT")
        ?? Environment.GetEnvironmentVariable("VIMM_DATA_ROOT")
        ?? AppContext.BaseDirectory);
}
