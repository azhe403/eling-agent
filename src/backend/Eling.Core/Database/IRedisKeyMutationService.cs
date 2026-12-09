namespace Eling.Core.Database;

/// <summary>
/// The agent-facing Redis mutations: one exact key per call, behind the
/// connection's per-operation permission and an approval.
///
/// <para>
/// Each method returns <see cref="RedisMutationResult"/> instead of throwing
/// for the outcomes a caller can act on (a refusal, a denial, a lost reply);
/// a bug or a server answer outside that vocabulary still throws.
/// </para>
/// </summary>
public interface IRedisKeyMutationService
{
    /// <summary>SET one string key, optionally with a TTL.</summary>
    Task<RedisMutationResult> SetAsync(
        DatabaseConnection connection,
        RedisDatabaseIndex database,
        string key,
        string value,
        int? ttlSeconds,
        string reason,
        CancellationToken ct = default);

    /// <summary>
    /// EXPIRE one key with a TTL, or PERSIST it to remove its expiry: exactly
    /// one of <paramref name="ttlSeconds"/> and <paramref name="persist"/>.
    /// A missing key (or a PERSIST with nothing to remove) executes with
    /// <see cref="RedisMutationResult.Applied"/> false, not an error.
    /// </summary>
    Task<RedisMutationResult> ExpireAsync(
        DatabaseConnection connection,
        RedisDatabaseIndex database,
        string key,
        int? ttlSeconds,
        bool persist,
        string reason,
        CancellationToken ct = default);

    /// <summary>
    /// DEL one exact key. A key that is already gone executes with
    /// <see cref="RedisMutationResult.Applied"/> false and asks nobody: there
    /// is nothing to approve, and nothing is deleted.
    /// </summary>
    Task<RedisMutationResult> DeleteAsync(
        DatabaseConnection connection,
        RedisDatabaseIndex database,
        string key,
        string reason,
        CancellationToken ct = default);
}
