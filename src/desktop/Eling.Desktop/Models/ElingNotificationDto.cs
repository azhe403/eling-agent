namespace Eling.Desktop.Models;

/// <summary>One entry of the notification feed as the backend reports it.</summary>
public sealed record ElingNotificationDto(
    string Id,
    string Kind,
    string Level,
    string Title,
    string Message,
    string Source,
    string? Workspace,
    string? Link,
    string? TargetId,
    string? DedupeKey,
    DateTimeOffset CreatedAt,
    DateTimeOffset? ReadAt);
