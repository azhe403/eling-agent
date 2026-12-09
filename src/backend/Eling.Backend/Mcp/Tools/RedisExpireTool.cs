using System.ComponentModel;
using Eling.Core.Database;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Server;

namespace Eling.Backend.Mcp.Tools;

/// <summary>
/// The <c>redis_expire</c> mutation: set one key's TTL, or persist it to
/// remove the expiry. The tool only resolves the connection and the database
/// index; the guards, the per-operation permission, the approval and the audit
/// live in <see cref="IRedisKeyMutationService"/>.
/// </summary>
[McpServerToolType]
public sealed class RedisExpireTool
{
    private readonly IDatabaseConnectionStore _databaseStore;
    private readonly IRedisKeyMutationService _redisMutationService;
    private readonly ILogger<RedisExpireTool> _logger;

    public RedisExpireTool(
        IDatabaseConnectionStore store,
        IRedisKeyMutationService mutationService,
        ILogger<RedisExpireTool> logger)
    {
        _databaseStore = store;
        _redisMutationService = mutationService;
        _logger = logger;
    }

    [McpServerTool(Name = "redis_expire"), Description("Set or remove one Redis key's expiry: EXPIRE with ttlSeconds, or PERSIST with persist=true - exactly one of the two. Every call needs dashboard approval or an auto-allow window. Key: not blank, at most 1024 UTF-8 bytes; ttlSeconds: at least 1. A missing key (or a PERSIST with no expiry) executes with applied=false, not an error.")]
    public async Task<RedisMutationResult> ExpireAsync(
        [Description("Connection id.")] string connectionId,
        [Description("Key whose expiry changes.")] string key,
        [Description("Why this change is needed; shown to the approver.")] string reason,
        [Description("Logical database index (0-15).")] int database = 0,
        [Description("Expiry in seconds (at least 1); exactly one of ttlSeconds and persist.")] int? ttlSeconds = null,
        [Description("Remove the expiry instead of setting one; exactly one of ttlSeconds and persist.")] bool persist = false,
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
            return await _redisMutationService.ExpireAsync(
                row, dbIndex, key, ttlSeconds, persist, reason, cancellationToken);
        }
        catch (Exception ex) when (ex is not NotSupportedException && ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Redis expire failed for {Id}", connectionId);
            throw new InvalidOperationException("redis expire failed");
        }
    }
}
