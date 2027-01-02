using System.ComponentModel;
using System.Text.Json;
using Eling.Core.Approval;
using Eling.Core.Audit;
using Eling.Core.Database;
using Eling.Core.Database.Mongo;
using ModelContextProtocol.Server;

namespace Eling.Backend.Mcp.Tools;

/// <summary>The <c>mongo_update</c> write: gated by the connection's own permission, then by a person or a grant.</summary>
[McpServerToolType]
public sealed class MongoUpdateTool
{
    private readonly IDatabaseConnectionStore _databaseConnectionStore;
    private readonly IMongoWriteService _mongoWriteService;
    private readonly IAuditLogger _mongoAudit;
    private readonly IToolApprovalGate _toolApprovalGate;

    public MongoUpdateTool(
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

    [McpServerTool(Name = "mongo_update"), Description("Update every document a filter matches in a MongoDB collection. Needs dashboard approval, or an auto-allow grant for mongo.update on that connection. The connection must permit agent update and must not be read-only. Nothing is written when more than maxAffected documents match. Never inserts. Returns how many matched and how many changed.")]
    public Task<MongoWriteResult> UpdateAsync(
        [Description("Connection id.")] string connectionId,
        [Description("Collection name.")] string collection,
        [Description("Query filter; must not be empty.")] JsonElement filter,
        [Description("Update operators, e.g. {\"$set\": {\"status\": \"open\"}}.")] JsonElement update,
        [Description("Why this change is needed; shown to the approver.")] string reason,
        [Description("Database name; may be left out when the connection names one.")] string? database = null,
        [Description("Document limit (1-1000).")] int maxAffected = MongoWriteLimits.DefaultMaxAffected,
        [Description("Only report how many documents match; asks nobody.")] bool dryRun = false,
        CancellationToken cancellationToken = default)
    {
        var request = new MongoUpdateRequest(
            database,
            collection,
            MongoToolRunner.Text(filter),
            MongoToolRunner.Text(update),
            maxAffected,
            dryRun);
        return MongoToolRunner.WriteAsync(
            _databaseConnectionStore,
            _mongoAudit,
            _toolApprovalGate,
            new MongoToolWrite(
                connectionId,
                database,
                collection,
                DatabaseAuditActions.MongoUpdate,
                MongoApprovalOperations.Update,
                reason,
                $"db.{collection}.updateMany({request.Filter}, {request.Update})",
                row => row.AllowAgentUpdate,
                MaxAffected: maxAffected),
            async row =>
            {
                var match = await _mongoWriteService.UpdateAsync(row, request with { DryRun = true }, cancellationToken);
                return new MongoWritePreflight<MongoWriteResult>(
                    (int)match.Matched, dryRun || match.Matched == 0 ? match : null);
            },
            row => _mongoWriteService.UpdateAsync(row, request, cancellationToken),
            result => (int)result.Affected,
            cancellationToken);
    }
}
