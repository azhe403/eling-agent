namespace Eling.Desktop.Models;

/// <summary>A form's test result: whether it is reachable and the sentence to show.</summary>
public sealed record ProbeOutcome(
    bool IsOnline,
    string Message);
