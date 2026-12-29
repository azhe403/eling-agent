using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;

namespace Eling.Core.Database;

/// <summary>Document counts for opened date families: one search per batch, kept five minutes, shared while pending.</summary>
public sealed class ElasticsearchDocCountCache
{
    public const int BatchSize = 100;
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan QueryTimeout = TimeSpan.FromSeconds(15);

    private readonly Func<DatabaseConnection, IReadOnlyList<string>, CancellationToken, Task<IReadOnlyDictionary<string, long>>> _countBatch;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<ElasticsearchDocCountCache>? _logger;
    private readonly ConcurrentDictionary<string, CountEntry> _entries = new(StringComparer.Ordinal);
    private readonly object _gate = new();

    public ElasticsearchDocCountCache(
        Func<DatabaseConnection, IReadOnlyList<string>, CancellationToken, Task<IReadOnlyDictionary<string, long>>> countBatch,
        TimeProvider? clock = null,
        ILogger<ElasticsearchDocCountCache>? logger = null)
    {
        _countBatch = countBatch;
        _timeProvider = clock ?? TimeProvider.System;
        _logger = logger;
    }

    /// <summary>The counts that could be read; a failed or timed-out name is left out.</summary>
    public async Task<IReadOnlyDictionary<string, long>> GetAsync(
        DatabaseConnection connection,
        IReadOnlyList<string> indices,
        CancellationToken ct)
    {
        var pending = new List<KeyValuePair<string, Task<long?>>>();
        lock (_gate)
        {
            var now = _timeProvider.GetUtcNow();
            var missing = new List<string>();
            foreach (var name in indices.Distinct(StringComparer.Ordinal))
            {
                // A kept count that came back empty failed, so it is counted again.
                if (_entries.TryGetValue(KeyOf(connection, name), out var live) && live.Expires > now && !(live.Count.IsCompleted && live.Count.Result is null))
                {
                    pending.Add(new KeyValuePair<string, Task<long?>>(name, live.Count));
                }
                else
                {
                    missing.Add(name);
                }
            }

            foreach (var batch in missing.Chunk(BatchSize))
            {
                StartBatch(connection, batch, now, pending);
            }
        }

        var values = await Task.WhenAll(pending.Select(item => item.Value)).WaitAsync(ct);
        var counts = new Dictionary<string, long>(StringComparer.Ordinal);
        for (var i = 0; i < pending.Count; i++)
        {
            if (values[i] is { } count) counts[pending[i].Key] = count;
        }

        return counts;
    }

    /// <summary>Drops every kept count of one connection, so the next read counts again.</summary>
    public void Invalidate(string connectionId)
    {
        var prefix = connectionId + "\n";
        foreach (var key in _entries.Keys.Where(key => key.StartsWith(prefix, StringComparison.Ordinal)))
        {
            _entries.TryRemove(key, out _);
        }
    }

    private void StartBatch(
        DatabaseConnection connection,
        IReadOnlyList<string> batch,
        DateTimeOffset now,
        List<KeyValuePair<string, Task<long?>>> pending)
    {
        var query = QueryBatchAsync(connection, batch);
        foreach (var name in batch)
        {
            var key = KeyOf(connection, name);
            var count = query.ContinueWith<long?>(
                task =>
                {
                    // A name the reply left out gets no number: it is never filled with zero.
                    if (task.Result is { } counts) return counts.TryGetValue(name, out var value) ? value : null;
                    if (_entries.TryGetValue(key, out var failed)) _entries.TryRemove(new KeyValuePair<string, CountEntry>(key, failed));
                    return null;
                },
                TaskScheduler.Default);
            var entry = new CountEntry(count, now + Lifetime);
            _entries[key] = entry;
            pending.Add(new KeyValuePair<string, Task<long?>>(name, count));
        }
    }

    private async Task<IReadOnlyDictionary<string, long>?> QueryBatchAsync(DatabaseConnection connection, IReadOnlyList<string> batch)
    {
        try
        {
            using var timeout = new CancellationTokenSource(QueryTimeout);
            return await _countBatch(connection, batch, timeout.Token);
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Elasticsearch document counts failed for {Connection} ({Count} indices)", connection.Id, batch.Count);
            return null;
        }
    }

    private static string KeyOf(DatabaseConnection connection, string name) => connection.Id + "\n" + name;
}
