namespace Eling.Backend.Agent.Infrastructure.ClaudeCode;

/// <summary>What one run of Claude Code needs. The message goes through the input, so it is in no process list.</summary>
public sealed record ClaudeTurnStart(
    string ProgramPath,
    IReadOnlyList<string> Arguments,
    string Workspace,
    string Message,
    string TurnName);
