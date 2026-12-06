namespace ViModManager.Core;

/// <summary>Stable strings for <see cref="ViModManager.Models.UndoRecord.Kind"/>.</summary>
public static class UndoKinds
{
    public const string Deploy = "deploy";
    public const string Unload = "unload";
    public const string Replace = "replace";
    public const string Repair = "repair";
    public const string Compact = "compact";
    public const string ClearHistory = "clear-history";
    public const string Remove = "remove";
    public const string DeploySet = "deploy-set";
    public const string RemoveProfile = "remove-profile";
    public const string RemoveScriptSet = "remove-script-set";
    public const string ProfileSwitch = "profile-switch";
}
