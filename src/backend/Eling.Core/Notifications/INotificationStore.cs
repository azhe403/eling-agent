namespace Eling.Core.Notifications;

/// <summary>
/// The feed's read/write contract. One implementation is shared by every
/// process on the machine (the JSON file store), so callers never coordinate
/// beyond this interface.
/// </summary>
public interface INotificationStore
{
    /// <summary>The feed, newest first; <paramref name="unreadOnly"/> hides read entries.</summary>
    Task<NotificationSnapshot> ListAsync(int limit = 50, bool unreadOnly = false, CancellationToken ct = default);

    /// <summary>Appends one entry (or upserts it when the draft carries a dedupe key).</summary>
    Task<ElingNotification> PublishAsync(NotificationDraft draft, CancellationToken ct = default);

    /// <summary>Marks the named entries read; returns whether anything changed.</summary>
    Task<bool> MarkReadAsync(IReadOnlyCollection<string> ids, CancellationToken ct = default);

    Task MarkAllReadAsync(CancellationToken ct = default);

    Task ClearAsync(CancellationToken ct = default);

    /// <summary>
    /// Marks the entry carrying <paramref name="targetId"/> read and rewrites its
    /// message with the outcome. False when no such entry exists.
    /// </summary>
    Task<bool> ResolveAsync(string targetId, string message, CancellationToken ct = default);
}
