using System.Runtime.CompilerServices;
using System.Threading.Channels;
using Eling.Core.Notifications;
using Microsoft.Extensions.Logging;

namespace Eling.Backend.Notifications;

/// <summary>
/// Typed push channel for the notification feed, feeding
/// <c>/api/events/notifications</c>. Same shape as
/// <c>CommitLeaseBroadcaster</c>: every frame is a full snapshot, every
/// subscriber gets the current snapshot first, and a duplicate frame is
/// indistinguishable from the original - so a reconnect resyncs without an
/// extra REST call and no client has to merge deltas.
/// </summary>
public sealed class NotificationBroadcaster : INotificationChangeNotifier
{
    private readonly object _lock = new();
    private readonly List<Channel<NotificationSnapshot>> _subscribers = [];
    private readonly Func<CancellationToken, Task<NotificationSnapshot>> _snapshotFactory;
    private readonly ILogger<NotificationBroadcaster> _logger;

    public NotificationBroadcaster(
        Func<CancellationToken, Task<NotificationSnapshot>> snapshotFactory,
        ILogger<NotificationBroadcaster> logger)
    {
        ArgumentNullException.ThrowIfNull(snapshotFactory);
        _snapshotFactory = snapshotFactory;
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>Publishes a prebuilt snapshot to every current subscriber.</summary>
    public void Publish(NotificationSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        lock (_lock)
        {
            foreach (var subscriber in _subscribers)
            {
                subscriber.Writer.TryWrite(snapshot);
            }
        }
    }

    /// <summary>Rebuilds the snapshot from the store and publishes it.</summary>
    public async Task NotifyAsync(CancellationToken ct = default)
    {
        try
        {
            Publish(await _snapshotFactory(ct).ConfigureAwait(false));
        }
        catch (Exception ex)
        {
            // One failed rebuild must never kill the stream: the next change
            // retries. Warn, not debug - a lost frame is otherwise
            // indistinguishable from a quiet feed.
            _logger.LogWarning(ex, "Notification snapshot rebuild failed; SSE subscribers not woken.");
        }
    }

    public async IAsyncEnumerable<NotificationSnapshot> SubscribeAsync(
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        var channel = Channel.CreateUnbounded<NotificationSnapshot>(
            new UnboundedChannelOptions { SingleReader = true, SingleWriter = false });

        lock (_lock)
        {
            _subscribers.Add(channel);
        }

        try
        {
            // The resync frame is this subscriber's own fact, not a broadcast,
            // so it is yielded from the enumerator and cannot starve behind
            // frames already queued.
            NotificationSnapshot? initial = null;
            try
            {
                initial = await _snapshotFactory(ct).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                // A store that cannot serve a snapshot yields no frame here;
                // the next change still reaches this subscriber.
                _logger.LogWarning(ex, "Initial notification snapshot failed; live frames still flow.");
            }

            if (initial is not null) yield return initial;

            while (await channel.Reader.WaitToReadAsync(ct))
            {
                while (channel.Reader.TryRead(out var item))
                {
                    yield return item;
                }
            }
        }
        finally
        {
            lock (_lock)
            {
                _subscribers.Remove(channel);
            }

            channel.Writer.TryComplete();
        }
    }
}
