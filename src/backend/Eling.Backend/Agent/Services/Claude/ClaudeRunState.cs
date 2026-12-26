namespace Eling.Backend.Agent.Services.Claude;

/// <summary>What one run of Claude Code has reported about itself so far.</summary>
internal sealed class ClaudeRunState
{
    /// <summary>The first chat message that a new session lacks until the model has answered.</summary>
    public int? MissingFrom { get; init; }

    public ClaudeRunFinished? Result { get; set; }

    public string? ErrorCode { get; set; }

    public ClaudeLimitReached? Limit { get; set; }

    /// <summary>The model has started to answer, so the session exists and holds the message.</summary>
    public bool HasAnswer { get; set; }
}
