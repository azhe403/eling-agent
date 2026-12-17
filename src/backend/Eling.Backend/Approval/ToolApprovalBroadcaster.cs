using System.Runtime.CompilerServices;
using System.Threading.Channels;

namespace Eling.Backend.Approval;

/// <summary>
/// Signal-only push channel for the approval queue, feeding
/// <c>/api/db-approvals/stream</c>. A frame carries no payload: the client
/// reloads the queue over the REST routes it already has, so there is no
/// snapshot to merge and a duplicate frame is harmless.
/// </summary>
public sealed class ToolApprovalBroadcaster
{
    private readonly object _lock = new();
    private readonly List<Channel<bool>> _subscribers = [];

    /// <summary>Wakes every current subscriber once.</summary>
    public void Publish()
    {
        lock (_lock)
        {
            foreach (var subscriber in _subscribers)
            {
                subscriber.Writer.TryWrite(true);
            }
        }
    }

    public async IAsyncEnumerable<bool> SubscribeAsync(
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        var channel = Channel.CreateUnbounded<bool>(
            new UnboundedChannelOptions { SingleReader = true, SingleWriter = false });

        lock (_lock)
        {
            _subscribers.Add(channel);
        }

        try
        {
            while (await channel.Reader.WaitToReadAsync(ct).ConfigureAwait(false))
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
