using System.Collections.Generic;
namespace Eling.Desktop.Models;

public abstract record ChatStreamEvent;

/// <summary><c>Notice</c> says that another provider than before runs this turn.</summary>
public record StreamStarted(
    string ChatId,
    string? Notice = null) : ChatStreamEvent;

public record StreamReasoning(string Delta) : ChatStreamEvent;

public record StreamDelta(string Delta) : ChatStreamEvent;

public record StreamTool(
    string? Id,
    string Name,
    string Arguments) : ChatStreamEvent;

public record StreamApproval(
    string ApprovalId,
    string CallId,
    string Name,
    string Arguments,
    string? Reason,
    IReadOnlyList<string>? Suggestions = null,
    string? PatternNote = null) : ChatStreamEvent;

public record StreamApprovalResolved(
    string ApprovalId,
    string CallId,
    string Decision) : ChatStreamEvent;

public record StreamToolResult(
    string? Id,
    string Name,
    string Output,
    bool? IsError,
    long? DurationMs,
    string? Outcome = null) : ChatStreamEvent;

/// <summary>
/// What one answer of the model used. <c>UsedTokens</c> is how full the context is, and <c>MaxTokens</c>
/// its size, null while it is not known. <c>OutputTokens</c> were written in <c>OutputMs</c>.
/// </summary>
public record StreamContext(
    long UsedTokens,
    long? MaxTokens = null,
    long OutputTokens = 0,
    long OutputMs = 0) : ChatStreamEvent;

public record StreamDone(TurnDto Turn) : ChatStreamEvent;

/// <summary><c>Code</c> names the failures the app can help with; older backends send none.</summary>
public record StreamFailed(
    string Message,
    string? Code = null) : ChatStreamEvent;
