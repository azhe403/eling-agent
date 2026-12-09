using StackExchange.Redis;

namespace Eling.Core.Database;

/// <summary>
/// <see cref="IRedisCommandRunner"/> over the existing connection pool.
///
/// <para>
/// Every member resolves the multiplexer through <see cref="IRedisConnectionPool"/>,
/// refuses a cluster or sentinel deployment, and only then picks the logical
/// database - the same order, and the same refusal wording
/// (<see cref="RedisRequirement.StandaloneOnly"/>), the read service uses.
/// The standalone check is repeated rather than shared because the read
/// service keeps it private; it is four lines, and the wording is the part
/// that must not drift, which it cannot while it lives in RedisRequirement.
/// </para>
/// </summary>
public sealed class StackExchangeRedisCommandRunner : IRedisCommandRunner
{
    private readonly IRedisConnectionPool _redisPool;

    public StackExchangeRedisCommandRunner(IRedisConnectionPool pool) => _redisPool = pool;

    public async Task SetAsync(
        DatabaseConnection connection,
        RedisDatabaseIndex database,
        string key,
        string value,
        int? ttlSeconds,
        CancellationToken ct = default)
    {
        var db = await GetDatabaseAsync(connection, database, ct);
        TimeSpan? expiry = ttlSeconds is { } ttl ? TimeSpan.FromSeconds(ttl) : null;
        // No NX/XX/KEEPTTL/GET: a plain SET is the whole contract.
        await db.StringSetAsync(key, value, expiry, keepTtl: false, when: When.Always, flags: CommandFlags.None);
    }

    public async Task<bool> ExpireAsync(
        DatabaseConnection connection,
        RedisDatabaseIndex database,
        string key,
        int ttlSeconds,
        CancellationToken ct = default)
    {
        var db = await GetDatabaseAsync(connection, database, ct);
        return await db.KeyExpireAsync(key, TimeSpan.FromSeconds(ttlSeconds), CommandFlags.None);
    }

    public async Task<bool> PersistAsync(
        DatabaseConnection connection,
        RedisDatabaseIndex database,
        string key,
        CancellationToken ct = default)
    {
        var db = await GetDatabaseAsync(connection, database, ct);
        return await db.KeyPersistAsync(key, CommandFlags.None);
    }

    public async Task<bool> DeleteAsync(
        DatabaseConnection connection,
        RedisDatabaseIndex database,
        string key,
        CancellationToken ct = default)
    {
        var db = await GetDatabaseAsync(connection, database, ct);
        return await db.KeyDeleteAsync(key, CommandFlags.None);
    }

    public async Task<RedisType> TypeAsync(
        DatabaseConnection connection,
        RedisDatabaseIndex database,
        string key,
        CancellationToken ct = default)
    {
        var db = await GetDatabaseAsync(connection, database, ct);
        return await db.KeyTypeAsync(key, CommandFlags.None);
    }

    public async Task<long> TtlSecondsAsync(
        DatabaseConnection connection,
        RedisDatabaseIndex database,
        string key,
        CancellationToken ct = default)
    {
        var db = await GetDatabaseAsync(connection, database, ct);
        var ttl = await db.KeyTimeToLiveAsync(key);
        // Redis's own -1 for "no expiry", kept rather than flattened to 0: a
        // key that never expires and a key about to are different facts.
        return ttl.HasValue ? (long)ttl.Value.TotalSeconds : -1L;
    }

    private async Task<IDatabase> GetDatabaseAsync(
        DatabaseConnection connection,
        RedisDatabaseIndex database,
        CancellationToken ct)
    {
        var mux = await _redisPool.GetAsync(connection, ct);
        EnsureStandalone(GetServer(mux));
        return mux.GetDatabase(database.Value);
    }

    private static IServer GetServer(IConnectionMultiplexer mux)
    {
        var endpoints = mux.GetEndPoints();
        if (endpoints.Length == 0) throw new InvalidOperationException("no endpoints");
        return mux.GetServer(endpoints[0]);
    }

    private static void EnsureStandalone(IServer server)
    {
        var type = server.ServerType;
        if (type == ServerType.Cluster || type == ServerType.Sentinel)
        {
            throw new NotSupportedException(RedisRequirement.StandaloneOnly);
        }
    }
}
