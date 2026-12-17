using System;
using System.Collections.Generic;
using System.Linq;

namespace ViModManager.Core;

/// <summary>Target folder readiness shown by the shell and Home.</summary>
public enum TargetState
{
    Unset,
    Missing,
    Ready,
}

/// <summary>What the game currently looks like, from the deployed package state.</summary>
public enum DeploymentState
{
    Vanilla,
    Modded,
    NeedsAttention,
}

/// <summary>Game folder and optional loader state.</summary>
public enum GameMode
{
    NotConfigured,
    Detected,
    Running,
    LoaderOff,
    Probe,
    Load,
}

/// <summary>
/// Explicit inputs to the pure <see cref="GameState"/> computation. Nothing is probed here, so the
/// result is deterministic and never writes to disk; callers gather the values from workspace state.
/// </summary>
public sealed record GameStateInputs(
    string? TargetPath,
    bool TargetExists,
    bool TargetAllowed,
    string? AppliedProfile,
    int ModCount,
    int EnabledCount,
    int DeployedCount,
    int DriftedCount,
    int MissingArchiveCount,
    int UnresolvedConflictCount,
    int MissingDependencyCount,
    int LowSpaceCount,
    bool HasGameFolder,
    bool GameDetected,
    bool GameRunning,
    bool LoaderInstalled,
    bool LoaderValid,
    bool LoaderProbeMode,
    bool LoaderSafeMode,
    IReadOnlyList<string>? ProfileNames = null,
    TimeSpan? LatestSaveBackupAge = null);

/// <summary>
/// One informational snapshot of the workspace used by the header status pill, the sidebar state
/// card and Home. It never triggers writes or deployment.
/// </summary>
public sealed record GameState(
    TargetState Target,
    DeploymentState Deployment,
    string Profile,
    GameMode Game,
    TimeSpan? LatestSaveBackupAge,
    int ModCount,
    int EnabledCount,
    int DeployedCount,
    IReadOnlyList<string> AttentionReasons)
{
    public const string CustomSelection = "custom selection";

    public static GameState From(GameStateInputs input)
    {
        ArgumentNullException.ThrowIfNull(input);

        TargetState target = string.IsNullOrWhiteSpace(input.TargetPath)
            ? TargetState.Unset
            : input.TargetExists ? TargetState.Ready : TargetState.Missing;

        var reasons = new List<string>();
        if (target == TargetState.Missing)
        {
            reasons.Add("Target folder is missing.");
        }
        else if (target == TargetState.Ready && !input.TargetAllowed)
        {
            reasons.Add("Target folder is read-only or cannot be used right now.");
        }

        if (input.DriftedCount > 0)
        {
            reasons.Add($"{input.DriftedCount} deployed file(s) changed outside the app.");
        }

        if (input.MissingArchiveCount > 0)
        {
            reasons.Add($"{input.MissingArchiveCount} package archive(s) are missing.");
        }

        if (input.UnresolvedConflictCount > 0)
        {
            reasons.Add($"{input.UnresolvedConflictCount} path overlap(s) need a winner.");
        }

        if (input.MissingDependencyCount > 0)
        {
            reasons.Add($"{input.MissingDependencyCount} dependency requirement(s) of enabled mods are not met.");
        }

        if (input.LowSpaceCount > 0)
        {
            reasons.Add("The target or backup drive is low on free space.");
        }

        DeploymentState deployment = reasons.Count > 0
            ? DeploymentState.NeedsAttention
            : input.DeployedCount > 0 ? DeploymentState.Modded : DeploymentState.Vanilla;

        string profile = CustomSelection;
        if (!string.IsNullOrWhiteSpace(input.AppliedProfile))
        {
            string applied = input.AppliedProfile.Trim();
            if (input.ProfileNames is null
                || input.ProfileNames.Any(name => string.Equals(name, applied, StringComparison.OrdinalIgnoreCase)))
            {
                profile = applied;
            }
        }

        GameMode game;
        if (!input.HasGameFolder || !input.GameDetected)
        {
            game = GameMode.NotConfigured;
        }
        else if (input.GameRunning)
        {
            game = GameMode.Running;
        }
        else if (!input.LoaderInstalled)
        {
            game = GameMode.Detected;
        }
        else if (!input.LoaderValid)
        {
            game = GameMode.LoaderOff;
        }
        else if (input.LoaderProbeMode || input.LoaderSafeMode)
        {
            game = GameMode.Probe;
        }
        else
        {
            game = GameMode.Load;
        }

        return new GameState(
            target,
            deployment,
            profile,
            game,
            input.LatestSaveBackupAge,
            input.ModCount,
            input.EnabledCount,
            input.DeployedCount,
            reasons);
    }

    public bool NeedsAttention => Deployment == DeploymentState.NeedsAttention;

    public string StatusText => Deployment switch
    {
        DeploymentState.Modded => "MODDED",
        DeploymentState.NeedsAttention => "NEEDS ATTENTION",
        _ => "VANILLA",
    };

    public string StatusTone => Deployment switch
    {
        DeploymentState.Modded => "modded",
        DeploymentState.NeedsAttention => "attention",
        _ => "neutral",
    };

    public string TargetText => Target switch
    {
        TargetState.Ready => "Target folder ready",
        TargetState.Missing => "Target folder missing",
        _ => "No target folder",
    };

    public string DeploymentText => Deployment switch
    {
        DeploymentState.Modded => $"{DeployedCount} deployed · {EnabledCount} enabled",
        DeploymentState.NeedsAttention => $"{AttentionReasons.Count} item(s) need attention",
        _ => $"{EnabledCount} enabled · nothing deployed",
    };

    public string GameText => Game switch
    {
        GameMode.Running => "Game running",
        GameMode.Detected => "Game detected in game folder",
        GameMode.LoaderOff => "Loader installed but not usable",
        GameMode.Probe => "Loader in probe mode",
        GameMode.Load => "Loader loading .asi files",
        _ => "Game folder not detected",
    };

    public string ProfileText => $"Profile: {Profile}";
}
