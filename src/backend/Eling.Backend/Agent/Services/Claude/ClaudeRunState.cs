using Eling.Backend.Agent.Ports;

namespace Eling.Backend.Agent.Services.Claude;

/// <summary>What one run of Claude Code has reported about itself so far.</summary>
internal sealed class ClaudeRunState
{
    /// <summary>The first chat message that a new session lacks until the model has answered.</summary>
    public int? MissingFrom { get; init; }

    /// <summary>The model of the last answer.</summary>
    public string? Model { get; set; }

    /// <summary>When the answer in progress began.</summary>
    public long MessageStarted { get; set; }

    public ModelUsage? Usage { get; set; }

    /// <summary>
    /// The context size of the model that answers the user. Other models can run beside it, and the name
    /// can carry a suffix for the size.
    /// </summary>
    public long? FindContextSize()
    {
        var sizes = Result?.ContextSizes;
        if (sizes is null or { Count: 0 })
        {
            return null;
        }

        var name = sizes.Keys.FirstOrDefault(key => key == Model || (Model is not null && key.StartsWith(Model + "[", StringComparison.Ordinal)));
        return name is not null ? sizes[name] : sizes.Count == 1 ? sizes.Values.First() : null;
    }

    public ClaudeRunFinished? Result { get; set; }

    public string? ErrorCode { get; set; }

    public ClaudeLimitReached? Limit { get; set; }

    /// <summary>The model has started to answer, so the session exists and holds the message.</summary>
    public bool HasAnswer { get; set; }
}
