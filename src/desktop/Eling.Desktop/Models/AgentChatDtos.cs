namespace Eling.Desktop.Models;

public record ChatSummaryDto(
    string Id,
    string Workspace,
    string Title,
    System.DateTimeOffset UpdatedAt);

/// <summary>One stored message. The fields after <c>ToolName</c> are missing on backends that predate them.</summary>
public record ChatMessageDto(
    string Role,
    string Text,
    string? ToolName,
    string? ToolCallId = null,
    List<ToolCallDto>? ToolCalls = null,
    bool? IsError = null,
    string? Outcome = null);

public record TurnDto(
    string ChatId,
    string Assistant,
    List<ToolCallDto> ToolCalls);

public record ToolCallDto(
    string? Id,
    string Name,
    string Arguments);
