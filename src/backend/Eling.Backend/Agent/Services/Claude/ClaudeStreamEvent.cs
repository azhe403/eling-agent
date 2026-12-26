namespace Eling.Backend.Agent.Services.Claude;

/// <summary>What one line of <c>--output-format stream-json</c> means for a turn.</summary>
public abstract record ClaudeStreamEvent;

public sealed record ClaudeSessionStarted(string SessionId) : ClaudeStreamEvent;

/// <summary><paramref name="Model"/> is the name of the model that answers.</summary>
public sealed record ClaudeMessageStarted(string? Model = null) : ClaudeStreamEvent;

/// <summary>The tokens of the last request and its answer, cached ones included.</summary>
public sealed record ClaudeContextUsed(
    long Tokens,
    long OutputTokens) : ClaudeStreamEvent;

public sealed record ClaudeTextBlockStarted : ClaudeStreamEvent;

public sealed record ClaudeTextDelta(string Text) : ClaudeStreamEvent;

public sealed record ClaudeThinkingDelta(string Text) : ClaudeStreamEvent;

/// <summary>A complete text block, which repeats the deltas that were sent before it.</summary>
public sealed record ClaudeTextBlock(string Text) : ClaudeStreamEvent;

public sealed record ClaudeToolUse(
    string Id,
    string Name,
    string InputJson) : ClaudeStreamEvent;

public sealed record ClaudeToolResult(
    string Id,
    string Output,
    bool IsError) : ClaudeStreamEvent;

/// <summary>The usage limit refused a request. Claude Code can still go on with paid extra usage.</summary>
public sealed record ClaudeLimitReached(DateTimeOffset? ResetsAt) : ClaudeStreamEvent;

/// <summary>A request to the model failed. The code is one of Claude Code's own, never free text.</summary>
public sealed record ClaudeRequestFailed(string ErrorCode) : ClaudeStreamEvent;

/// <summary>
/// The last message of a run. <paramref name="IsError"/> decides, because <paramref name="Subtype"/>
/// can be "success" for a run that failed. The texts are only for recognising a failure.
/// <paramref name="ContextSizes"/> has the context size of each model that ran.
/// </summary>
public sealed record ClaudeRunFinished(
    bool IsError,
    string Subtype,
    string Text,
    string ErrorText,
    int? ApiStatus,
    IReadOnlyDictionary<string, long> ContextSizes) : ClaudeStreamEvent;
