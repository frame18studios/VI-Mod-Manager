namespace ViModManager.Core;

/// <summary>Result of a one-step undo attempt.</summary>
public sealed record UndoOutcome(bool Success, string Kind, string Message);
