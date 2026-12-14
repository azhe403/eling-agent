namespace Eling.Core.Notifications;

/// <summary>Does nothing; the default when a host has no notification store.</summary>
public sealed class NullNotificationPublisher : INotificationPublisher
{
    public static readonly NullNotificationPublisher Instance = new();

    public Task PublishAsync(NotificationDraft draft, CancellationToken ct = default) => Task.CompletedTask;

    public Task ResolveAsync(string targetId, string message, CancellationToken ct = default) => Task.CompletedTask;
}
