using System.ComponentModel;
using System.Text.Json;
using Eling.Core.Approval;
using Eling.Core.Audit;
using Eling.Core.Database;
using Eling.Core.Database.Mongo;
using ModelContextProtocol.Server;

namespace Eling.Backend.Mcp.Tools;

/// <summary>The <c>mongo_insert</c> write: gated by the connection's own permission, then by a person or a grant.</summary>
[McpServerToolType]
public sealed class MongoInsertTool
{
    private readonly IDatabaseConnectionStore _databaseConnectionStore;
    private readonly IMongoWriteService _mongoWriteService;
    private readonly IAuditLogger _mongoAudit;
    private readonly IToolApprovalGate _toolApprovalGate;

    public MongoInsertTool(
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

    [McpServerTool(Name = "mongo_insert"), Description("Insert documents into a MongoDB collection. Needs dashboard approval, or an auto-allow grant for mongo.insert on that connection. The connection must permit agent insert and must not be read-only. A document without an _id gets one. The insert stops at the first document the server refuses and keeps the ones before it. A collection that does not exist is created. Returns the count and the ids.")]
    public Task<MongoInsertResult> InsertAsync(
        [Description("Connection id.")] string connectionId,
        [Description("Collection name.")] string collection,
        [Description("One document, or an array of 1-100; Extended JSON such as {\"$oid\": \"...\"} and {\"$date\": \"...\"} sets the type.")] JsonElement documents,
        [Description("Why this change is needed; shown to the approver.")] string reason,
        [Description("Database name; may be left out when the connection names one.")] string? database = null,
        CancellationToken cancellationToken = default)
    {
        var text = MongoToolRunner.Text(documents);
        return MongoToolRunner.WriteAsync(
            _databaseConnectionStore,
            _mongoAudit,
            _toolApprovalGate,
            new MongoToolWrite(
                connectionId,
                database,
                collection,
                DatabaseAuditActions.MongoInsert,
                MongoApprovalOperations.Insert,
                reason,
                $"db.{collection}.insertMany({text})",
                row => row.AllowAgentInsert),
            _ => Task.FromResult(new MongoWritePreflight<MongoInsertResult>(_mongoWriteService.CountDocuments(text), null)),
            row => _mongoWriteService.InsertAsync(row, new MongoInsertRequest(database, collection, text), cancellationToken),
            result => result.Inserted,
            cancellationToken);
    }
}
