namespace Eling.Core.Notifications;

/// <summary>
/// The whole feed view a subscriber renders: the capped list, newest first, and
/// the unread count across everything (not just the page).
/// </summary>
public sealed record NotificationSnapshot(
    IReadOnlyList<ElingNotification> Notifications,
    int Unread);
