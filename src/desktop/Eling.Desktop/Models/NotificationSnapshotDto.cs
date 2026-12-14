namespace Eling.Desktop.Models;

/// <summary>
/// One full frame of the notification stream: the capped feed newest first and
/// the unread count across the whole store. Frames replace state, never patch it.
/// </summary>
public sealed record NotificationSnapshotDto(
    IReadOnlyList<ElingNotificationDto> Notifications,
    int Unread);
