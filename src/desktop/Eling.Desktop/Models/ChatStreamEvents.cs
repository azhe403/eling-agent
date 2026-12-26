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
    string? Reason) : ChatStreamEvent;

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

public record StreamDone(TurnDto Turn) : ChatStreamEvent;

/// <summary><c>Code</c> names the failures the app can help with; older backends send none.</summary>
public record StreamFailed(
    string Message,
    string? Code = null) : ChatStreamEvent;
