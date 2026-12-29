using Eling.Backend.Agent.Ports;
using Eling.Backend.Dtos;

namespace Eling.Backend.Agent.Services;

public abstract record TurnStreamEvent;

/// <summary><paramref name="Notice"/> is set when another provider than before runs this turn.</summary>
public record TurnStarted(
    string ChatId,
    string? Notice = null) : TurnStreamEvent;

public record TurnReasoningDelta(string Delta) : TurnStreamEvent;

public record TurnTextDelta(string Delta) : TurnStreamEvent;

public record TurnToolCall(ToolCallDto Call) : TurnStreamEvent;

public record TurnApprovalRequested(
    string ApprovalId,
    ToolCallDto Call,
    string Reason,
    ApprovalPatterns? Patterns = null) : TurnStreamEvent;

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

/// <summary>What one answer of the model used. <paramref name="MaxTokens"/> is null while the size of the context is not known.</summary>
public record TurnContext(
    ModelUsage Usage,
    long? MaxTokens) : TurnStreamEvent;

public record TurnDone(TurnResponse Response) : TurnStreamEvent;

public record TurnFailed(
    string Message,
    string? Code = null) : TurnStreamEvent;
