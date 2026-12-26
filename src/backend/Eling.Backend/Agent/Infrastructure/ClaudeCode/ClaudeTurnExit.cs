namespace Eling.Backend.Agent.Infrastructure.ClaudeCode;

/// <summary>How a run ended. <paramref name="IsSessionLost"/> means the session to resume does not exist.</summary>
public sealed record ClaudeTurnExit(
    int ExitCode,
    bool IsSessionLost);
