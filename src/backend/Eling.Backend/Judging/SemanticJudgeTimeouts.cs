using Eling.Backend.Agent.Services;

namespace Eling.Backend.Judging;

/// <summary>Default seconds for one judge call, per provider kind.</summary>
public static class SemanticJudgeTimeouts
{
    public const int ApiSeconds = 10;

    /// <summary>A Claude Code call takes about three seconds; this stays inside the 30 second save budget.</summary>
    public const int ClaudeCodeSeconds = 20;

    public static int ForKind(LlmProviderKind kind, int apiSeconds = ApiSeconds) =>
        kind == LlmProviderKind.ClaudeCode ? ClaudeCodeSeconds : apiSeconds;
}
