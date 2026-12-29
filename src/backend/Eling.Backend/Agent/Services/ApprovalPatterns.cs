namespace Eling.Backend.Agent.Services;

/// <summary>What an approval card offers to save, or why it offers nothing.</summary>
public sealed record ApprovalPatterns(
    IReadOnlyList<string> Suggestions,
    string? Note);
