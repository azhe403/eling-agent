using StackExchange.Redis;

namespace Eling.Core.Database;

/// <summary>
/// The thin seam between the mutation pipeline and the Redis client: one
/// method per command the pipeline may run, each on one exact key.
///
/// <para>
/// Deliberately not <see cref="IRedisKeyReadService"/>'s shape: the console's
/// general command surface must never be reachable from a mutation, so only
/// the handful of single-key commands the three tools need are here. There is
/// no prefix, pattern or multi-key member, which is what makes
/// <c>FLUSHDB</c>/<c>FLUSHALL</c> unreachable by construction rather than by
/// a whitelist.
/// </para>
/// </summary>
public interface IRedisCommandRunner
{
    /// <summary>
    /// A plain SET, with an expiry when <paramref name="ttlSeconds"/> is given
    /// and none otherwise - a plain SET without a TTL clears an existing
    /// expiry, exactly as Redis does.
    /// </summary>
    Task SetAsync(
        DatabaseConnection connection,
        RedisDatabaseIndex database,
        string key,
        string value,
        int? ttlSeconds,
        CancellationToken ct = default);

    /// <summary>EXPIRE on one key; false when the key does not exist.</summary>
    Task<bool> ExpireAsync(
        DatabaseConnection connection,
        RedisDatabaseIndex database,
        string key,
        int ttlSeconds,
        CancellationToken ct = default);

    /// <summary>PERSIST on one key; false when there was no expiry to remove.</summary>
    Task<bool> PersistAsync(
        DatabaseConnection connection,
        RedisDatabaseIndex database,
        string key,
        CancellationToken ct = default);

    /// <summary>DEL on one key; false when the key was already gone.</summary>
    Task<bool> DeleteAsync(
        DatabaseConnection connection,
        RedisDatabaseIndex database,
        string key,
        CancellationToken ct = default);

    /// <summary>The key's type; <see cref="RedisType.None"/> when it does not exist.</summary>
    Task<RedisType> TypeAsync(
        DatabaseConnection connection,
        RedisDatabaseIndex database,
        string key,
        CancellationToken ct = default);

    /// <summary>
    /// The key's TTL in seconds. -1 means no expiry - and also a missing key,
    /// because StackExchange.Redis reports both as no expiry; callers that
    /// need the distinction probe <see cref="TypeAsync"/> first
    /// (<see cref="RedisType.None"/> means the key does not exist).
    /// </summary>
    Task<long> TtlSecondsAsync(
        DatabaseConnection connection,
        RedisDatabaseIndex database,
        string key,
        CancellationToken ct = default);
}
