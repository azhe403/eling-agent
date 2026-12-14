using System.Text;
using Eling.Core.Audit;
using Microsoft.Extensions.Logging;
using StackExchange.Redis;

namespace Eling.Core.Database;

/// <summary>
/// The <c>redis_set</c>, <c>redis_expire</c> and <c>redis_delete</c>
/// pipelines: guards, eligibility, the set-only type check, the delete probe,
/// approval, re-check, command, cache eviction, audit.
///
/// <para>
/// The order is the contract. Arguments are judged before the connection is
/// touched, so a bad key never depends on a server being reachable. The
/// connection is judged before the approval is requested, so nobody is asked
/// to approve a write that could not run. And the connection is read again
/// after the approval - it may have waited for a person - so a flag turned
/// off meanwhile refuses instead of writing on a stale snapshot. That re-read
/// row is the one the command and the cache eviction use, never the
/// pre-approval snapshot.
/// </para>
/// <para>
/// A lost reply is classified <see cref="RedisMutationStatus.Unknown"/>, never
/// retried: the command may have run, so the caller is told to re-read with
/// <c>redis_inspect</c>. The value never reaches the audit trail, the log or
/// the result.
/// </para>
/// </summary>
public sealed class RedisKeyMutationService : IRedisKeyMutationService
{
    /// <summary>The key cap: the same 1024 bytes the key routes enforce.</summary>
    private const int MaxKeyBytes = 1024;

    /// <summary>The value cap: the same 64 KB the inspect preview caps at.</summary>
    private const int MaxValueBytes = 64 * 1024;

    /// <summary>How much of the value or key contents an approval card may show.</summary>
    private const int MaxPreviewBytes = 1024;

    private readonly IRedisCommandRunner _redisRunner;
    private readonly IRedisApprovalGate _gate;
    private readonly IRedisReadCache _redisCache;
    private readonly IDatabaseConnectionStore _databaseStore;
    private readonly IRedisKeyReadService _redisReadService;
    private readonly IAuditLogger _audit;
    private readonly ILogger<RedisKeyMutationService>? _logger;

    public RedisKeyMutationService(
        IRedisCommandRunner runner,
        IRedisApprovalGate gate,
        IRedisReadCache cache,
        IDatabaseConnectionStore store,
        IRedisKeyReadService read,
        IAuditLogger audit,
        ILogger<RedisKeyMutationService>? logger = null)
    {
        _redisRunner = runner;
        _gate = gate;
        _redisCache = cache;
        _databaseStore = store;
        _redisReadService = read;
        _audit = audit;
        _logger = logger;
    }

    public async Task<RedisMutationResult> SetAsync(
        DatabaseConnection connection,
        RedisDatabaseIndex database,
        string key,
        string value,
        int? ttlSeconds,
        string reason,
        CancellationToken ct = default)
    {
        const string action = DatabaseAuditActions.RedisSet;

        // --- argument guards: no connection is touched for a bad argument ---
        if (string.IsNullOrWhiteSpace(key))
            return await RefuseAsync(connection, key, action, "key must not be blank", ct);
        if (ByteCount(key) > MaxKeyBytes)
            return await RefuseAsync(connection, key, action, $"key must be at most {MaxKeyBytes} bytes of UTF-8", ct);
        if (ByteCount(value) > MaxValueBytes)
            return await RefuseAsync(connection, key, action, $"value must be at most {MaxValueBytes} bytes of UTF-8", ct);
        if (ttlSeconds is < 1)
            return await RefuseAsync(connection, key, action, "ttlSeconds must be at least 1", ct);

        // --- eligibility of the snapshot the caller holds ---
        if (ConnectionRefusal(connection, RedisMutationOperation.Set, connection.AllowRedisSet) is { } refusal)
            return await RefuseAsync(connection, key, action, refusal, ct);

        // --- a plain SET would replace a collection with a string ---
        RedisType type;
        try
        {
            type = await _redisRunner.TypeAsync(connection, database, key, ct);
        }
        catch (OperationCanceledException ex) when (ct.IsCancellationRequested)
        {
            _logger?.LogDebug(ex, "Redis TYPE cancelled for {Key} on {ConnectionId}", key, connection.Id);
            throw;
        }
        catch (NotSupportedException ex)
        {
            // Cluster or sentinel: a policy refusal, not a server failure.
            _logger?.LogWarning(ex, "Redis deployment refused for {ConnectionId}", connection.Id);
            return await RefuseAsync(connection, key, action, ex.Message, ct);
        }
        catch (Exception ex) when (ex is RedisException or TimeoutException)
        {
            _logger?.LogWarning(ex, "Redis TYPE failed for {Key} on {ConnectionId}", key, connection.Id);
            return await FailedAsync(connection, key, action, "the key's type could not be read; nothing was written", ct);
        }

        if (type is not RedisType.None and not RedisType.String)
        {
            var held = type.ToString().ToLowerInvariant();
            return await RefuseAsync(
                connection,
                key,
                action,
                $"key '{key}' holds a {held}, not a string; redis_set only writes strings - delete it first with redis_delete",
                ct);
        }

        // --- approval ---
        var request = new RedisApprovalRequest(
            RedisApprovalOperations.Set,
            connection.Id,
            connection.Name,
            connection.Environment,
            database,
            key,
            CappedPreview(value),
            ttlSeconds,
            Persist: false,
            reason);

        var approval = await RequestApprovalAsync(request, connection, action, ct);
        if (approval.Denial is not null)
            return approval.Denial;

        // --- the row may have changed while a person was deciding ---
        var fresh = await _databaseStore.FindAsync(connection.Id, ct);
        if (fresh is null)
            return await RefuseAsync(connection, key, action, $"connection '{connection.Id}' no longer exists", ct);
        if (ConnectionRefusal(fresh, RedisMutationOperation.Set, fresh.AllowRedisSet) is { } changed)
            return await RefuseAsync(connection, key, action, changed, ct);

        // --- the write: against the row just validated, not the snapshot ---
        try
        {
            await _redisRunner.SetAsync(fresh, database, key, value, ttlSeconds, ct);
        }
        catch (RedisTimeoutException ex)
        {
            // Sent, but the reply never came back. Evict as well: the write
            // may have landed, so the cached inspection must not outlive it.
            _logger?.LogWarning(ex, "Redis SET timed out for {Key} on {ConnectionId}; the reply was lost", key, fresh.Id);
            _redisCache.RemoveKey(fresh.Id, database, key);
            return await UnknownAsync(connection, key, action, "SET", ct);
        }
        catch (RedisConnectionException ex) when (DefinitelyNotSent(ex))
        {
            _logger?.LogWarning(ex, "Redis SET could not reach the server for {Key} on {ConnectionId}", key, fresh.Id);
            return await FailedAsync(connection, key, action, "the Redis connection could not be established; the SET was not sent", ct);
        }
        catch (RedisConnectionException ex)
        {
            // The connection broke after the command may have been sent: the
            // reply is lost, so claiming it did not run would be a guess.
            _logger?.LogWarning(ex, "Redis SET lost its connection for {Key} on {ConnectionId}; the reply may be lost", key, fresh.Id);
            _redisCache.RemoveKey(fresh.Id, database, key);
            return await UnknownAsync(connection, key, action, "SET", ct);
        }
        catch (RedisException ex)
        {
            // The server answered with an error (WRONGTYPE from a race, ...):
            // an answer, so nothing was written.
            _logger?.LogWarning(ex, "Redis SET was rejected for {Key} on {ConnectionId}", key, fresh.Id);
            return await FailedAsync(connection, key, action, "the server rejected the SET; nothing was written", ct);
        }
        catch (OperationCanceledException ex) when (ct.IsCancellationRequested)
        {
            _logger?.LogDebug(ex, "Redis SET cancelled for {Key} on {ConnectionId}", key, fresh.Id);
            throw;
        }

        // The cached inspection now describes a value nobody can read: evict
        // before any reader can be served the old answer.
        _redisCache.RemoveKey(fresh.Id, database, key);

        var message = ttlSeconds is { } ttl
            ? $"key '{key}' was set with a {ttl}s TTL"
            : $"key '{key}' was set with no expiry";
        return await ExecutedAsync(connection, key, action, approval.Mode, applied: true, message, ct);
    }

    public async Task<RedisMutationResult> ExpireAsync(
        DatabaseConnection connection,
        RedisDatabaseIndex database,
        string key,
        int? ttlSeconds,
        bool persist,
        string reason,
        CancellationToken ct = default)
    {
        const string action = DatabaseAuditActions.RedisExpire;
        var command = persist ? "PERSIST" : "EXPIRE";

        // --- argument guards: no connection is touched for a bad argument ---
        if (string.IsNullOrWhiteSpace(key))
            return await RefuseAsync(connection, key, action, "key must not be blank", ct);
        if (ByteCount(key) > MaxKeyBytes)
            return await RefuseAsync(connection, key, action, $"key must be at most {MaxKeyBytes} bytes of UTF-8", ct);
        if (ttlSeconds is < 1)
            return await RefuseAsync(connection, key, action, "ttlSeconds must be at least 1", ct);
        // Exactly one: a TTL with persist, or neither, is not a request.
        if ((ttlSeconds is not null) == persist)
            return await RefuseAsync(connection, key, action, "give exactly one of ttlSeconds or persist", ct);

        // --- eligibility of the snapshot the caller holds ---
        if (ConnectionRefusal(connection, RedisMutationOperation.Expire, connection.AllowRedisExpire) is { } refusal)
            return await RefuseAsync(connection, key, action, refusal, ct);

        // --- the deployment is probed before anyone is asked ---
        // The type is not needed here (EXPIRE and PERSIST answer for a missing
        // key themselves), but the probe is the only place the runner refuses a
        // cluster or sentinel connection - so it runs now, and such a
        // connection is refused before an approval card appears, as in delete.
        try
        {
            await _redisRunner.TypeAsync(connection, database, key, ct);
        }
        catch (OperationCanceledException ex) when (ct.IsCancellationRequested)
        {
            _logger?.LogDebug(ex, "Redis TYPE cancelled for {Key} on {ConnectionId}", key, connection.Id);
            throw;
        }
        catch (NotSupportedException ex)
        {
            // Cluster or sentinel: a policy refusal, not a server failure.
            _logger?.LogWarning(ex, "Redis deployment refused for {ConnectionId}", connection.Id);
            return await RefuseAsync(connection, key, action, ex.Message, ct);
        }
        catch (Exception ex) when (ex is RedisException or TimeoutException)
        {
            _logger?.LogWarning(ex, "Redis TYPE failed for {Key} on {ConnectionId}", key, connection.Id);
            return await FailedAsync(connection, key, action, "the key's type could not be read; nothing was changed", ct);
        }

        // --- approval ---
        var request = new RedisApprovalRequest(
            RedisApprovalOperations.Expire,
            connection.Id,
            connection.Name,
            connection.Environment,
            database,
            key,
            ValuePreview: null,
            ttlSeconds,
            persist,
            reason);

        var approval = await RequestApprovalAsync(request, connection, action, ct);
        if (approval.Denial is not null)
            return approval.Denial;

        // --- the row may have changed while a person was deciding ---
        var fresh = await _databaseStore.FindAsync(connection.Id, ct);
        if (fresh is null)
            return await RefuseAsync(connection, key, action, $"connection '{connection.Id}' no longer exists", ct);
        if (ConnectionRefusal(fresh, RedisMutationOperation.Expire, fresh.AllowRedisExpire) is { } changed)
            return await RefuseAsync(connection, key, action, changed, ct);

        // --- the command: against the row just validated, not the snapshot ---
        bool applied;
        try
        {
            applied = persist
                ? await _redisRunner.PersistAsync(fresh, database, key, ct)
                : await _redisRunner.ExpireAsync(fresh, database, key, ttlSeconds!.Value, ct);
        }
        catch (RedisTimeoutException ex)
        {
            // Sent, but the reply never came back. Evict as well: the command
            // may have run, so the cached inspection must not outlive it.
            _logger?.LogWarning(ex, "Redis {Command} timed out for {Key} on {ConnectionId}; the reply was lost", command, key, fresh.Id);
            _redisCache.RemoveKey(fresh.Id, database, key);
            return await UnknownAsync(connection, key, action, command, ct);
        }
        catch (RedisConnectionException ex) when (DefinitelyNotSent(ex))
        {
            _logger?.LogWarning(ex, "Redis {Command} could not reach the server for {Key} on {ConnectionId}", command, key, fresh.Id);
            return await FailedAsync(connection, key, action, $"the Redis connection could not be established; the {command} was not sent", ct);
        }
        catch (RedisConnectionException ex)
        {
            // The connection broke after the command may have been sent: the
            // reply is lost, so claiming it did not run would be a guess.
            _logger?.LogWarning(ex, "Redis {Command} lost its connection for {Key} on {ConnectionId}; the reply may be lost", command, key, fresh.Id);
            _redisCache.RemoveKey(fresh.Id, database, key);
            return await UnknownAsync(connection, key, action, command, ct);
        }
        catch (RedisException ex)
        {
            _logger?.LogWarning(ex, "Redis {Command} was rejected for {Key} on {ConnectionId}", command, key, fresh.Id);
            return await FailedAsync(connection, key, action, $"the server rejected the {command}; nothing was changed", ct);
        }
        catch (NotSupportedException ex)
        {
            // Cluster or sentinel: a policy refusal, not a server failure.
            // The deployment is only probed by the runner, so this lands
            // after the approval - unlike the type probe in SetAsync.
            _logger?.LogWarning(ex, "Redis deployment refused for {ConnectionId}", fresh.Id);
            return await RefuseAsync(connection, key, action, ex.Message, ct);
        }
        catch (OperationCanceledException ex) when (ct.IsCancellationRequested)
        {
            _logger?.LogDebug(ex, "Redis {Command} cancelled for {Key} on {ConnectionId}", command, key, fresh.Id);
            throw;
        }

        // The cached inspection may describe the old TTL (or no expiry at
        // all): evict before a reader can be served the stale answer.
        _redisCache.RemoveKey(fresh.Id, database, key);

        var message = persist
            ? (applied ? $"key '{key}' no longer expires" : $"key '{key}' had no expiry to remove")
            : (applied ? $"key '{key}' expires in {ttlSeconds}s" : $"key '{key}' does not exist; no expiry was set");
        return await ExecutedAsync(connection, key, action, approval.Mode, applied, message, ct);
    }

    public async Task<RedisMutationResult> DeleteAsync(
        DatabaseConnection connection,
        RedisDatabaseIndex database,
        string key,
        string reason,
        CancellationToken ct = default)
    {
        const string action = DatabaseAuditActions.RedisDelete;

        // --- argument guards: no connection is touched for a bad argument ---
        if (string.IsNullOrWhiteSpace(key))
            return await RefuseAsync(connection, key, action, "key must not be blank", ct);
        if (ByteCount(key) > MaxKeyBytes)
            return await RefuseAsync(connection, key, action, $"key must be at most {MaxKeyBytes} bytes of UTF-8", ct);

        // --- eligibility of the snapshot the caller holds ---
        if (ConnectionRefusal(connection, RedisMutationOperation.Delete, connection.AllowRedisDelete) is { } refusal)
            return await RefuseAsync(connection, key, action, refusal, ct);

        // --- a missing key asks nobody: there is nothing to delete ---
        RedisType type;
        try
        {
            type = await _redisRunner.TypeAsync(connection, database, key, ct);
        }
        catch (OperationCanceledException ex) when (ct.IsCancellationRequested)
        {
            _logger?.LogDebug(ex, "Redis TYPE cancelled for {Key} on {ConnectionId}", key, connection.Id);
            throw;
        }
        catch (NotSupportedException ex)
        {
            // Cluster or sentinel: a policy refusal, not a server failure.
            _logger?.LogWarning(ex, "Redis deployment refused for {ConnectionId}", connection.Id);
            return await RefuseAsync(connection, key, action, ex.Message, ct);
        }
        catch (Exception ex) when (ex is RedisException or TimeoutException)
        {
            _logger?.LogWarning(ex, "Redis TYPE failed for {Key} on {ConnectionId}", key, connection.Id);
            return await FailedAsync(connection, key, action, "the key's type could not be read; nothing was deleted", ct);
        }

        if (type == RedisType.None)
            return await ExecutedAsync(connection, key, action, approval: null, applied: false,
                $"key '{key}' does not exist; nothing was deleted", ct);

        // --- the card: the TTL and the content preview ---
        // TTL is only meaningful now that the type probe found the key:
        // -1 then means "no expiry", not "missing".
        long ttlSeconds;
        try
        {
            ttlSeconds = await _redisRunner.TtlSecondsAsync(connection, database, key, ct);
        }
        catch (OperationCanceledException ex) when (ct.IsCancellationRequested)
        {
            _logger?.LogDebug(ex, "Redis TTL cancelled for {Key} on {ConnectionId}", key, connection.Id);
            throw;
        }
        catch (NotSupportedException ex)
        {
            _logger?.LogWarning(ex, "Redis deployment refused for {ConnectionId}", connection.Id);
            return await RefuseAsync(connection, key, action, ex.Message, ct);
        }
        catch (Exception ex) when (ex is RedisException or TimeoutException)
        {
            _logger?.LogWarning(ex, "Redis TTL failed for {Key} on {ConnectionId}", key, connection.Id);
            return await FailedAsync(connection, key, action, "the key's TTL could not be read; nothing was deleted", ct);
        }

        KeyInspectResult inspection;
        try
        {
            // Live, not cached: the approver must see what is about to
            // disappear, not a snapshot from an earlier read.
            inspection = await _redisReadService.InspectAsync(connection, database, key, ct, preferCache: false);
        }
        catch (OperationCanceledException ex) when (ct.IsCancellationRequested)
        {
            _logger?.LogDebug(ex, "Redis INSPECT cancelled for {Key} on {ConnectionId}", key, connection.Id);
            throw;
        }
        catch (KeyNotFoundException ex)
        {
            // Gone between the probe and the inspection: the same answer as
            // a missing key - nothing to approve, nothing deleted.
            _logger?.LogInformation(ex, "Redis key {Key} vanished before approval on {ConnectionId}", key, connection.Id);
            return await ExecutedAsync(connection, key, action, approval: null, applied: false,
                $"key '{key}' does not exist; nothing was deleted", ct);
        }
        catch (NotSupportedException ex)
        {
            _logger?.LogWarning(ex, "Redis deployment refused for {ConnectionId}", connection.Id);
            return await RefuseAsync(connection, key, action, ex.Message, ct);
        }
        catch (Exception ex) when (ex is RedisException or TimeoutException)
        {
            _logger?.LogWarning(ex, "Redis INSPECT failed for {Key} on {ConnectionId}", key, connection.Id);
            return await FailedAsync(connection, key, action, "the key could not be inspected for the approval card; nothing was deleted", ct);
        }

        // --- approval ---
        // -1 is "no expiry" once the key was found, so a null TTL is honest;
        // the preview says which it is.
        var cardTtl = ttlSeconds < 0 ? (int?)null : (int)Math.Min(ttlSeconds, int.MaxValue);
        var request = new RedisApprovalRequest(
            RedisApprovalOperations.Delete,
            connection.Id,
            connection.Name,
            connection.Environment,
            database,
            key,
            CardPreview(type, ttlSeconds, inspection),
            cardTtl,
            Persist: false,
            reason);

        var approval = await RequestApprovalAsync(request, connection, action, ct);
        if (approval.Denial is not null)
            return approval.Denial;

        // --- the row may have changed while a person was deciding ---
        var fresh = await _databaseStore.FindAsync(connection.Id, ct);
        if (fresh is null)
            return await RefuseAsync(connection, key, action, $"connection '{connection.Id}' no longer exists", ct);
        if (ConnectionRefusal(fresh, RedisMutationOperation.Delete, fresh.AllowRedisDelete) is { } changed)
            return await RefuseAsync(connection, key, action, changed, ct);

        // --- the command: against the row just validated, not the snapshot ---
        bool applied;
        try
        {
            applied = await _redisRunner.DeleteAsync(fresh, database, key, ct);
        }
        catch (RedisTimeoutException ex)
        {
            // Sent, but the reply never came back. Evict as well: the command
            // may have run, so the cached inspection must not outlive it.
            _logger?.LogWarning(ex, "Redis DEL timed out for {Key} on {ConnectionId}; the reply was lost", key, fresh.Id);
            _redisCache.RemoveKey(fresh.Id, database, key);
            return await UnknownAsync(connection, key, action, "DEL", ct);
        }
        catch (RedisConnectionException ex) when (DefinitelyNotSent(ex))
        {
            _logger?.LogWarning(ex, "Redis DEL could not reach the server for {Key} on {ConnectionId}", key, fresh.Id);
            return await FailedAsync(connection, key, action, "the Redis connection could not be established; the DEL was not sent", ct);
        }
        catch (RedisConnectionException ex)
        {
            // The connection broke after the command may have been sent: the
            // reply is lost, so claiming it did not run would be a guess.
            _logger?.LogWarning(ex, "Redis DEL lost its connection for {Key} on {ConnectionId}; the reply may be lost", key, fresh.Id);
            _redisCache.RemoveKey(fresh.Id, database, key);
            return await UnknownAsync(connection, key, action, "DEL", ct);
        }
        catch (RedisException ex)
        {
            _logger?.LogWarning(ex, "Redis DEL was rejected for {Key} on {ConnectionId}", key, fresh.Id);
            return await FailedAsync(connection, key, action, "the server rejected the DEL; nothing was deleted", ct);
        }
        catch (NotSupportedException ex)
        {
            // Cluster or sentinel: a policy refusal, not a server failure.
            // The deployment is only probed by the runner, so this lands
            // after the approval - unlike the type probe.
            _logger?.LogWarning(ex, "Redis deployment refused for {ConnectionId}", fresh.Id);
            return await RefuseAsync(connection, key, action, ex.Message, ct);
        }
        catch (OperationCanceledException ex) when (ct.IsCancellationRequested)
        {
            _logger?.LogDebug(ex, "Redis DEL cancelled for {Key} on {ConnectionId}", key, fresh.Id);
            throw;
        }

        // A deleted key's cached inspection is a lie: evict before a reader
        // can be served it - also when the key was already gone.
        _redisCache.RemoveKey(fresh.Id, database, key);

        var message = applied
            ? $"key '{key}' was deleted"
            : $"key '{key}' was already gone; nothing was deleted";
        return await ExecutedAsync(connection, key, action, approval.Mode, applied, message, ct);
    }

    /// <summary>
    /// The connection-level refusals, in the order a caller can act on them:
    /// wrong provider, read-only environment, this operation's flag. Null when
    /// the connection may mutate. Run twice - on the request's snapshot and
    /// again after approval - so it stays a pure function of the row.
    /// </summary>
    private static string? ConnectionRefusal(DatabaseConnection connection, RedisMutationOperation operation, bool allowed)
    {
        if (connection.Provider != DatabaseProvider.Redis)
            return RedisRequirement.NotRedis(connection, "key mutation");
        if (connection.Environment == DatabaseEnvironment.ReadOnly)
            return "mutations are not allowed on a read-only connection";
        if (!allowed)
        {
            var name = OperationName(operation);
            return $"redis {name} is not allowed on connection '{connection.Id}': enable the {name} permission for this connection";
        }
        return null;
    }

    /// <summary>The key mutation a refusal names, so its flag and its message share one spelling.</summary>
    private enum RedisMutationOperation
    {
        Set,
        Expire,
        Delete,
    }

    private static string OperationName(RedisMutationOperation operation) => operation switch
    {
        RedisMutationOperation.Set => "set",
        RedisMutationOperation.Expire => "expire",
        RedisMutationOperation.Delete => "delete",
        _ => throw new ArgumentOutOfRangeException(nameof(operation), operation, "unknown redis mutation"),
    };

    private static int ByteCount(string text) => Encoding.UTF8.GetByteCount(text);

    /// <summary>
    /// True only when the connection never existed, so the command could not
    /// have been sent. Any other connection failure may have happened after
    /// the send: the reply is lost and the honest answer is <c>unknown</c>.
    /// </summary>
    private static bool DefinitelyNotSent(RedisConnectionException ex) =>
        ex.FailureType == ConnectionFailureType.UnableToConnect;

    /// <summary>
    /// The delete approval card's preview: what the key holds, how long it
    /// would still live, and the first KB of its contents - the approver has
    /// to see what disappears. The TTL is read only after the key was found,
    /// so -1 here means no expiry (a missing key never reaches the card).
    /// </summary>
    private static string CardPreview(RedisType type, long ttlSeconds, KeyInspectResult inspection)
    {
        var ttl = ttlSeconds < 0 ? "no expiry" : $"{ttlSeconds}s";
        var text = new StringBuilder()
            .Append("type: ").Append(type.ToString().ToLowerInvariant())
            .Append(" · ttl: ").Append(ttl);
        foreach (var entry in inspection.Preview.Entries)
        {
            text.Append('\n');
            if (entry.Field is { } field) text.Append(field).Append(": ");
            text.Append(entry.Value ?? "null");
        }
        if (inspection.Preview.Truncated) text.Append("\n…");
        return CappedPreview(text.ToString());
    }

    /// <summary>
    /// The text as a card may show it: whole while it fits the preview cap,
    /// otherwise cut at a character boundary so a multi-byte character is
    /// never split in half. The ellipsis is counted inside the cap.
    /// </summary>
    private static string CappedPreview(string text)
    {
        if (ByteCount(text) <= MaxPreviewBytes) return text;

        // Reserve the ellipsis so the result never exceeds the cap.
        var budget = MaxPreviewBytes - ByteCount("…");
        var chars = 0;
        var bytes = 0;
        while (chars < text.Length)
        {
            // A surrogate pair is one character: stepping by two keeps the
            // cut from leaving half of one at the end.
            var step = char.IsHighSurrogate(text[chars]) && chars + 1 < text.Length ? 2 : 1;
            var chunk = Encoding.UTF8.GetByteCount(text.AsSpan(chars, step));
            if (bytes + chunk > budget) break;
            bytes += chunk;
            chars += step;
        }

        return text[..chars] + "…";
    }

    /// <summary>
    /// Ask the gate and map its answer once for every mutation: a denied or
    /// expired request becomes the refusal result, an approved one the
    /// approval mode (<c>auto</c> for a standing grant, <c>manual</c> for a
    /// click). The request stays with its operation - a set carries a value
    /// preview, a delete its card, an expire its TTL.
    /// </summary>
    private async Task<ApprovalOutcome> RequestApprovalAsync(
        RedisApprovalRequest request,
        DatabaseConnection connection,
        string action,
        CancellationToken ct)
    {
        var approval = await _gate.RequestAsync(request, ct);
        if (!approval.Approved)
        {
            var denial = approval.Expired
                ? await ExpiredAsync(connection, request.Key, action, ct)
                : await DeniedAsync(connection, request.Key, action, ct);
            return new ApprovalOutcome(denial, null);
        }

        return new ApprovalOutcome(null, approval.Auto ? "auto" : "manual");
    }

    /// <summary>A gate answer already mapped: the refusal to return, or the approval mode.</summary>
    private sealed record ApprovalOutcome(
        RedisMutationResult? Denial,
        string? Mode);

    private Task<RedisMutationResult> RefuseAsync(
        DatabaseConnection connection, string key, string action, string message, CancellationToken ct) =>
        FinishAsync(connection, key, action, AuditOutcome.Denied, approval: null,
            RedisMutationResult.Refused(message), ct);

    private Task<RedisMutationResult> DeniedAsync(
        DatabaseConnection connection, string key, string action, CancellationToken ct) =>
        FinishAsync(connection, key, action, AuditOutcome.Denied, approval: null,
            RedisMutationResult.Denied("the approval request was denied"), ct);

    private Task<RedisMutationResult> ExpiredAsync(
        DatabaseConnection connection, string key, string action, CancellationToken ct) =>
        FinishAsync(connection, key, action, AuditOutcome.Denied, approval: null,
            RedisMutationResult.Expired("the approval request expired before anyone answered"), ct);

    private Task<RedisMutationResult> FailedAsync(
        DatabaseConnection connection, string key, string action, string message, CancellationToken ct) =>
        FinishAsync(connection, key, action, AuditOutcome.Error, approval: null,
            RedisMutationResult.Failed(message), ct);

    private Task<RedisMutationResult> UnknownAsync(
        DatabaseConnection connection, string key, string action, string command, CancellationToken ct) =>
        FinishAsync(connection, key, action, AuditOutcome.Error, approval: null,
            RedisMutationResult.Unknown(
                $"the {command} may have run but the reply was lost: re-read the key with redis_inspect and do not retry blindly"),
            ct);

    private Task<RedisMutationResult> ExecutedAsync(
        DatabaseConnection connection, string key, string action, string? approval, bool applied, string message, CancellationToken ct) =>
        FinishAsync(connection, key, action, AuditOutcome.Success, approval,
            RedisMutationResult.Executed(applied, approval, message), ct);

    /// <summary>
    /// Record the attempt, then hand the result back: one audit entry per
    /// attempt, whatever it came to. The key is the query; the value is never
    /// part of the entry.
    /// </summary>
    private async Task<RedisMutationResult> FinishAsync(
        DatabaseConnection connection,
        string key,
        string action,
        AuditOutcome outcome,
        string? approval,
        RedisMutationResult result,
        CancellationToken ct)
    {
        await _audit.RecordAsync(new AuditEvent
        {
            Trail = AuditTrail.Change,
            Category = AuditCategory.Database,
            Action = action,
            Target = connection.Id,
            Outcome = outcome,
            Query = key,
            // The approval mode has no field of its own on the event; Status
            // is the free-form slot the change trail already carries.
            Metadata = approval is null ? null : new AuditMetadata { Status = approval }
        }, ct);
        return result;
    }
}
