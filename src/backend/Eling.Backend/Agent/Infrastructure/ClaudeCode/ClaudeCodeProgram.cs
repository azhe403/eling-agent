namespace Eling.Backend.Agent.Infrastructure.ClaudeCode;

/// <summary>Where the program is, or why it cannot be used. Exactly one of the two is set.</summary>
public sealed record ClaudeCodeProgram(
    string? Path,
    string? Problem);
