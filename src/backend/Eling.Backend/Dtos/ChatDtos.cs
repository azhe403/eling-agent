namespace Eling.Backend.Dtos;

public record ChatSummary(
    string Id,
    string Workspace,
    string Title,
    DateTimeOffset UpdatedAt);

public record ChatMessageDto(
    string Role,
    string Text,
    string? ToolName,
    string? ToolCallId,
    List<ToolCallDto>? ToolCalls,
    bool IsError,
    string? Outcome);

public record SendMessageRequest(
    string Workspace,
    string Message,
    string? ChatId,
    string? ApprovalMode = null,
    bool Retry = false,
    string? ProviderId = null,
    string? Model = null);

/// <summary><paramref name="UsedClaudeCode"/> means Claude Code has its own copy of messages of this chat. <paramref name="ContextTokens"/> is how full the context is with this provider and model.</summary>
public record ChatSelectionView(
    string? ProviderId,
    string? Model,
    string? Kind,
    bool Missing,
    bool UsedClaudeCode = false,
    long? ContextTokens = null);

public record ChatSelectionRequest(
    string? ProviderId,
    string? Model);

public record ApprovalDecisionRequest(
    string? Decision,
    string? Note = null,
    IReadOnlyList<string>? Patterns = null);

public record ToolCallDto(
    string Id,
    string Name,
    string Arguments);

public record TurnResponse(
    string ChatId,
    string Assistant,
    List<ToolCallDto> ToolCalls);
