using System.ComponentModel;
using Eling.Core.Database;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Server;

namespace Eling.Backend.Mcp.Tools;

/// <summary>
/// The <c>redis_delete</c> mutation: one exact key, never a pattern or a
/// prefix. The tool only resolves the connection and the database index; the
/// guards, the per-operation permission, the approval and the audit live in
/// <see cref="IRedisKeyMutationService"/>.
/// </summary>
[McpServerToolType]
public sealed class RedisDeleteTool
{
    private readonly IDatabaseConnectionStore _databaseStore;
    private readonly IRedisKeyMutationService _redisMutationService;
    private readonly ILogger<RedisDeleteTool> _logger;

    public RedisDeleteTool(
        IDatabaseConnectionStore store,
        IRedisKeyMutationService mutationService,
        ILogger<RedisDeleteTool> logger)
    {
        _databaseStore = store;
        _redisMutationService = mutationService;
        _logger = logger;
    }

    [McpServerTool(Name = "redis_delete"), Description("Delete one exact Redis key - never a pattern, prefix or several keys. Every call needs dashboard approval or an auto-allow window. Key: not blank, at most 1024 UTF-8 bytes. A key that is already gone executes with applied=false and asks nobody.")]
    public async Task<RedisMutationResult> DeleteAsync(
        [Description("Connection id.")] string connectionId,
        [Description("Exact key to delete.")] string key,
        [Description("Why this change is needed; shown to the approver.")] string reason,
        [Description("Logical database index (0-15).")] int database = 0,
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
            return await _redisMutationService.DeleteAsync(row, dbIndex, key, reason, cancellationToken);
        }
        catch (Exception ex) when (ex is not NotSupportedException && ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Redis delete failed for {Id}", connectionId);
            throw new InvalidOperationException("redis delete failed");
        }
    }
}
