namespace Eling.Backend.Agent.Ports;

/// <summary>A line for the input of Claude Code. The next one is sent only after an answer that names <paramref name="Id"/>.</summary>
public sealed record ClaudeCodeQuestion(
    string Id,
    string Line);
