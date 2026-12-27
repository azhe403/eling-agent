namespace Eling.Desktop.Models;

/// <summary>What was filled in when a dialog of the Apiker page was confirmed.</summary>
public sealed record ApikerDialogAnswer(
    string Name,
    string Command,
    string? TargetId);
