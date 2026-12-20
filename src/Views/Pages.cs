namespace ViModManager.Views;

/// <summary>Stable page indices for the eight sidebar destinations in approved display order.</summary>
public static class Pages
{
    public const int Home = 0;
    public const int Library = 1;
    public const int LoadOrder = 2;
    public const int Profiles = 3;
    public const int Game = 4;
    public const int Target = 5;
    public const int Activity = 6;
    public const int Settings = 7;
    public const int Count = 8;
}

/// <summary>Sub-tab indices for destinations that group related views.</summary>
public static class Tabs
{
    public const int HomeOverview = 0;
    public const int HomeHealth = 1;
    public const int HomeCount = 2;

    public const int LibraryMods = 0;
    public const int LibraryFiles = 1;
    public const int LibraryCount = 2;

    public const int ProfilesList = 0;
    public const int ProfilesCollections = 1;
    public const int ProfilesCount = 2;

    public const int GameIntegration = 0;
    public const int GameSaves = 1;
    public const int GameSessions = 2;
    public const int GameLive = 3;
    public const int GameCount = 4;

    public const int TargetFolder = 0;
    public const int TargetSnapshots = 1;
    public const int TargetScripts = 2;
    public const int TargetContainers = 3;
    public const int TargetCount = 4;

    public const int ActivityHistory = 0;
    public const int ActivityTrash = 1;
    public const int ActivityCount = 2;
}
