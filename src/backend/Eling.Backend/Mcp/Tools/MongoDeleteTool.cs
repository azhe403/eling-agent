using System.ComponentModel;
using System.Text.Json;
using Eling.Core.Approval;
using Eling.Core.Audit;
using Eling.Core.Database;
using Eling.Core.Database.Mongo;
using ModelContextProtocol.Server;

namespace Eling.Backend.Mcp.Tools;

/// <summary>The <c>mongo_delete</c> write: gated by the connection's own permission, then by a person or a grant.</summary>
[McpServerToolType]
public sealed class MongoDeleteTool
{
    private readonly IDatabaseConnectionStore _databaseConnectionStore;
    private readonly IMongoWriteService _mongoWriteService;
    private readonly IAuditLogger _mongoAudit;
    private readonly IToolApprovalGate _toolApprovalGate;

    public MongoDeleteTool(
        IDatabaseConnectionStore store,
        IMongoWriteService writeService,
        IAuditLogger audit,
        IToolApprovalGate gate)
    {
        _databaseConnectionStore = store;
        _mongoWriteService = writeService;
        _mongoAudit = audit;
        _toolApprovalGate = gate;
    }

    [McpServerTool(Name = "mongo_delete"), Description("Delete every document a filter matches in a MongoDB collection. Needs dashboard approval, or an auto-allow grant for mongo.delete on that connection. It cannot be undone. The connection must permit agent delete and must not be read-only. Nothing is deleted when more than maxAffected documents match. Returns how many matched and how many were deleted.")]
    public Task<MongoWriteResult> DeleteAsync(
        [Description("Connection id.")] string connectionId,
        [Description("Collection name.")] string collection,
        [Description("Query filter; must not be empty.")] JsonElement filter,
        [Description("Why this change is needed; shown to the approver.")] string reason,
        [Description("Database name; may be left out when the connection names one.")] string? database = null,
        [Description("Document limit (1-1000).")] int maxAffected = MongoWriteLimits.DefaultMaxAffected,
        [Description("Only report how many documents match; asks nobody.")] bool dryRun = false,
        CancellationToken cancellationToken = default)
    {
        var request = new MongoDeleteRequest(database, collection, MongoToolRunner.Text(filter), maxAffected, dryRun);
        return MongoToolRunner.WriteAsync(
            _databaseConnectionStore,
            _mongoAudit,
            _toolApprovalGate,
            new MongoToolWrite(
                connectionId,
                database,
                collection,
                DatabaseAuditActions.MongoDelete,
                MongoApprovalOperations.Delete,
                reason,
                $"db.{collection}.deleteMany({request.Filter})",
                row => row.AllowAgentDelete,
                MaxAffected: maxAffected),
            async row =>
            {
                var match = await _mongoWriteService.DeleteAsync(row, request with { DryRun = true }, cancellationToken);
                return new MongoWritePreflight<MongoWriteResult>(
                    (int)match.Matched, dryRun || match.Matched == 0 ? match : null);
            },
            row => _mongoWriteService.DeleteAsync(row, request, cancellationToken),
            result => (int)result.Affected,
            cancellationToken);
    }
}
