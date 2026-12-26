using Eling.Backend.Dtos;

namespace Eling.Backend.Agent.Services;

public abstract record TurnStreamEvent;

public record TurnStarted(string ChatId) : TurnStreamEvent;

public record TurnReasoningDelta(string Delta) : TurnStreamEvent;

public record TurnTextDelta(string Delta) : TurnStreamEvent;

public record TurnToolCall(ToolCallDto Call) : TurnStreamEvent;

public record TurnApprovalRequested(
    string ApprovalId,
    ToolCallDto Call,
    string Reason) : TurnStreamEvent;

public record TurnApprovalResolved(
    string ApprovalId,
    string CallId,
    string Decision) : TurnStreamEvent;

public record TurnToolResult(
    string CallId,
    string ToolName,
    string Output,
    string Outcome,
    long DurationMs) : TurnStreamEvent
{
    public bool IsError => Outcome != ToolOutcome.Ok;
}

public record TurnDone(TurnResponse Response) : TurnStreamEvent;

public record TurnFailed(
    string Message,
    string? Code = null) : TurnStreamEvent;
