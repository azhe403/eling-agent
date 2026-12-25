namespace Eling.Backend.Agent.Services;

/// <summary>What one tool call produced. The duration excludes the wait for an approval.</summary>
public sealed record AgentToolResult(
    string Output,
    string Outcome,
    long DurationMs = 0)
{
    public bool IsError => Outcome != ToolOutcome.Ok;
}
