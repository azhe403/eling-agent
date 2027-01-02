using MongoDB.Driver;

namespace Eling.Core.Database.Mongo;

/// <summary>
/// Cache of <see cref="MongoClient"/> instances keyed by connection id. Bounded to
/// 8 entries (least recently used goes first) with a five-minute idle sweep, like
/// <see cref="ElasticsearchClientCache"/>.
/// <para>
/// An evicted client is dropped, not disposed: a read on another thread may still
/// be using it, and the driver keeps clusters with equal settings in a shared
/// registry, so disposing one here could close a pool another entry still uses.
/// </para>
/// </summary>
public sealed class MongoClientCache : IMongoClientCache, IDisposable
{
    private const int MaxConnections = 8;
    private static readonly TimeSpan IdleTimeout = TimeSpan.FromMinutes(5);

    private sealed class Entry
    {
        public required string ConnectionString { get; init; }
        public required IMongoClient Client { get; init; }
        public DateTimeOffset LastUsed { get; set; }
    }

    private readonly Lock _clientLock = new();
    private readonly Dictionary<string, Entry> _clientEntries = new(StringComparer.Ordinal);
    private readonly Timer _idleTimer;

    public MongoClientCache(TimeSpan? evictionInterval = null)
    {
        var interval = evictionInterval ?? TimeSpan.FromMinutes(1);
        _idleTimer = new Timer(_ => EvictIdle(), null, interval, interval);
    }

    public IMongoClient GetOrCreate(DatabaseConnection connection)
    {
        lock (_clientLock)
        {
            if (_clientEntries.TryGetValue(connection.Id, out var existing)
                && string.Equals(existing.ConnectionString, connection.ConnectionString, StringComparison.Ordinal))
            {
                existing.LastUsed = DateTimeOffset.UtcNow;
                return existing.Client;
            }

            _clientEntries.Remove(connection.Id);
            if (_clientEntries.Count >= MaxConnections)
            {
                _clientEntries.Remove(_clientEntries.MinBy(pair => pair.Value.LastUsed).Key);
            }

            var client = BuildClient(connection.ConnectionString);
            _clientEntries[connection.Id] = new Entry
            {
                ConnectionString = connection.ConnectionString,
                Client = client,
                LastUsed = DateTimeOffset.UtcNow,
            };
            return client;
        }
    }

    public void Invalidate(string connectionId)
    {
        lock (_clientLock)
        {
            _clientEntries.Remove(connectionId);
        }
    }

    public void Dispose()
    {
        _idleTimer.Dispose();
        lock (_clientLock)
        {
            _clientEntries.Clear();
        }
    }

    private void EvictIdle()
    {
        var cutoff = DateTimeOffset.UtcNow - IdleTimeout;
        lock (_clientLock)
        {
            foreach (var id in _clientEntries.Where(pair => pair.Value.LastUsed < cutoff).Select(pair => pair.Key).ToList())
            {
                _clientEntries.Remove(id);
            }
        }
    }

    private static IMongoClient BuildClient(string connectionString)
    {
        MongoClientSettings settings;
        try
        {
            settings = MongoClientSettings.FromConnectionString(connectionString);
        }
        catch (Exception ex)
        {
            // The driver's text can quote the whole string, password included.
            throw new MongoOperationException(MongoFailureKind.BadRequest,
                "the connection string is not a valid MongoDB connection string (mongodb:// or mongodb+srv://)", ex);
        }

        settings.ServerSelectionTimeout = MongoReadLimits.ServerSelection;
        settings.ConnectTimeout = MongoReadLimits.ServerSelection;
        settings.MaxConnectionPoolSize = 10;
        return new MongoClient(settings);
    }
}
