namespace Eling.Desktop.Models;

/// <summary>The answer to one change: the outcome, and the text to show when it is not saved.</summary>
public sealed record AllowRuleCall(
    AllowRuleOutcome Outcome,
    string Message);
