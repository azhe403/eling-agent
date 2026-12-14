namespace Eling.Core.Notifications;

/// <summary>
/// The write side handed to producers. Separate from the store so a producer
/// (an MCP host, a scheduler) never needs the read API, and so a host can wire
/// a no-op publisher when notifications are not configured.
/// </summary>
public interface INotificationPublisher
{
    Task PublishAsync(NotificationDraft draft, CancellationToken ct = default);

    Task ResolveAsync(string targetId, string message, CancellationToken ct = default);
}
