namespace Eling.Core.Notifications;

/// <summary>
/// Wakes the live feed after a store mutation. The dashboard owner implements
/// it with its SSE broadcaster; hosts without subscribers leave it unbound.
/// </summary>
public interface INotificationChangeNotifier
{
    Task NotifyAsync(CancellationToken ct = default);
}
