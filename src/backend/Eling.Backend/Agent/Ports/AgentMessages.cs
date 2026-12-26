namespace Eling.Backend.Agent.Ports;

public enum AgentRole
{
    System,
    User,
    Assistant,
    Tool
}

/// <summary>
/// One turn of conversation. <paramref name="ToolCalls"/> is set on an assistant
/// message that called tools and MUST be replayed verbatim with it: a `tool`
/// message is only valid as the answer to a declared tool_call, so dropping these
/// orphans the tool message and providers reject the whole request.
/// <paramref name="IsPartial"/> marks the text of a turn that failed or was stopped, so it is no answer.
/// </summary>
public record AgentMessage(
    AgentRole Role,
    string Text,
    string? ToolCallId = null,
    string? ToolName = null,
    IReadOnlyList<ToolCallRequest>? ToolCalls = null,
    bool IsError = false,
    string? Outcome = null,
    bool IsPartial = false);

public record ToolDefinition(
    string Name,
    string Description,
    string ParametersJsonSchema);

public record ToolCallRequest(
    string Id,
    string Name,
    string ArgumentsJson);

/// <summary>
/// One provider round-trip. <paramref name="SessionId"/> is the chat's own id,
/// carried through so the gateway can label the request to the provider — it is
/// not a user setting and never comes from configuration. <paramref name="Provider"/> travels with
/// the request, so chats that run at the same time never share one.
/// </summary>
public record SingleShotRequest(
    string Model,
    IReadOnlyList<AgentMessage> Messages,
    IReadOnlyList<ToolDefinition> Tools,
    string? SessionId = null,
    ProviderEndpoint? Provider = null);

/// <summary><paramref name="Usage"/> is null when the provider does not say.</summary>
public record SingleShotResult(
    string? AssistantText,
    IReadOnlyList<ToolCallRequest> ToolCalls,
    string? FinishReason = null,
    ModelUsage? Usage = null);

public abstract record ChatStreamEvent;

public record ChatTextDelta(string Delta) : ChatStreamEvent;

/// <summary>Provider reasoning. Shown while streaming, never stored or sent back.</summary>
public record ChatReasoningDelta(string Delta) : ChatStreamEvent;

public record ChatToolRequest(ToolCallRequest Call) : ChatStreamEvent;

public record ChatFinishReasonEvent(string Reason) : ChatStreamEvent;

/// <summary><paramref name="ReasoningTokens"/> is the part of <paramref name="OutputTokens"/> that the model only thought.</summary>
public record ChatUsageEvent(
    long InputTokens,
    long OutputTokens,
    long ReasoningTokens = 0) : ChatStreamEvent;
