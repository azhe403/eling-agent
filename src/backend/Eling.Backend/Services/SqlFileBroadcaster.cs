using System.Runtime.CompilerServices;
using System.Threading.Channels;
using Eling.Core.Database.SqlFiles;

namespace Eling.Backend.Services;

/// <summary>
/// Push channel for the SQL workspace. Every subscriber receives the current
/// list as its first frame, then a fresh list after every mutation. The list is
/// re-read from the shared store, so a frame from any process is complete and
/// a subscriber that reconnects resyncs without polling.
/// </summary>
public sealed class SqlFileBroadcaster
{
    private readonly object _lock = new();
    private readonly List<Channel<IReadOnlyList<SqlFile>>> _subscribers = [];
    private readonly ISqlFileStore _sqlStore;

    public SqlFileBroadcaster(ISqlFileStore store)
    {
        _sqlStore = store ?? throw new ArgumentNullException(nameof(store));
    }

    public async IAsyncEnumerable<IReadOnlyList<SqlFile>> SubscribeAsync(
        [EnumeratorCancellation] CancellationToken ct)
    {
        var channel = Channel.CreateUnbounded<IReadOnlyList<SqlFile>>(
            new UnboundedChannelOptions { SingleReader = true, SingleWriter = false });

        lock (_lock) _subscribers.Add(channel);

        try
        {
            yield return await _sqlStore.ListAsync(ct);
            await foreach (var snapshot in channel.Reader.ReadAllAsync(ct))
            {
                yield return snapshot;
            }
        }
        finally
        {
            lock (_lock) _subscribers.Remove(channel);
        }
    }

    public async Task PublishAsync(CancellationToken ct = default)
    {
        var snapshot = await _sqlStore.ListAsync(ct);
        Publish(snapshot);
    }

    private void Publish(IReadOnlyList<SqlFile> snapshot)
    {
        lock (_lock)
        {
            foreach (var subscriber in _subscribers)
            {
                subscriber.Writer.TryWrite(snapshot);
            }
        }
    }
}
