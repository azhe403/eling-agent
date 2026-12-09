using System.ComponentModel;
using Eling.Core.Database;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Server;

namespace Eling.Backend.Mcp.Tools;

/// <summary>
/// The <c>redis_set</c> mutation: one exact key, one string value, optionally
/// with a TTL. The tool only resolves the connection and the database index;
/// the guards, the per-operation permission, the approval and the audit live
/// in <see cref="IRedisKeyMutationService"/>.
/// </summary>
[McpServerToolType]
public sealed class RedisSetTool
{
    private readonly IDatabaseConnectionStore _databaseStore;
    private readonly IRedisKeyMutationService _redisMutationService;
    private readonly ILogger<RedisSetTool> _logger;

    public RedisSetTool(
        IDatabaseConnectionStore store,
        IRedisKeyMutationService mutationService,
        ILogger<RedisSetTool> logger)
    {
        _databaseStore = store;
        _redisMutationService = mutationService;
        _logger = logger;
    }

    [McpServerTool(Name = "redis_set"), Description("Set one Redis string key, optionally with a TTL. Every call needs dashboard approval or an auto-allow window. Key: not blank, at most 1024 UTF-8 bytes; value: at most 64 KB UTF-8; ttlSeconds: at least 1. A plain SET without a TTL clears an existing expiry. Refuses a key that holds a non-string type. Returns status, applied, approval and message; read the value back with redis_inspect.")]
    public async Task<RedisMutationResult> SetAsync(
        [Description("Connection id.")] string connectionId,
        [Description("Key to write.")] string key,
        [Description("Value to store.")] string value,
        [Description("Why this change is needed; shown to the approver.")] string reason,
        [Description("Logical database index (0-15).")] int database = 0,
        [Description("Expiry in seconds (at least 1); omit for no expiry.")] int? ttlSeconds = null,
        CancellationToken cancellationToken = default)
    {
        var row = await _databaseStore.FindAsync(connectionId, cancellationToken);
        if (row is null) throw new KeyNotFoundException("connection not found");
        if (row.Provider != DatabaseProvider.Redis)
        {
            throw new InvalidOperationException(RedisRequirement.NotRedis(row, "key mutation"));
        }
        if (!RedisDatabaseIndex.TryCreate(database, out var dbIndex))
        {
            throw new ArgumentException(RedisDatabaseIndex.Refusal);
        }

        try
        {
            return await _redisMutationService.SetAsync(
                row, dbIndex, key, value, ttlSeconds, reason, cancellationToken);
        }
        catch (Exception ex) when (ex is not NotSupportedException && ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Redis set failed for {Id}", connectionId);
            throw new InvalidOperationException("redis set failed");
        }
    }
}
