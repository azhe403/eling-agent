using System.ComponentModel;
using System.Text.Json;
using Eling.Core.Audit;
using Eling.Core.Database;
using Eling.Core.Database.Mongo;
using ModelContextProtocol.Server;

namespace Eling.Backend.Mcp.Tools;

/// <summary>The <c>mongo_aggregate</c> read.</summary>
[McpServerToolType]
public sealed class MongoAggregateTool
{
    private readonly IDatabaseConnectionStore _databaseConnectionStore;
    private readonly IMongoReadService _mongoReadService;
    private readonly IAuditLogger _mongoAudit;

    public MongoAggregateTool(
        IDatabaseConnectionStore store,
        IMongoReadService readService,
        IAuditLogger audit)
    {
        _databaseConnectionStore = store;
        _mongoReadService = readService;
        _mongoAudit = audit;
    }

    [McpServerTool(Name = "mongo_aggregate"), Description("Run an aggregation pipeline on a MongoDB collection (read-only): $out, $merge, $changeStream and server-side JavaScript are refused. Returns up to 100 documents and whether more follow.")]
    public Task<MongoDocumentPage> AggregateAsync(
        [Description("Connection id.")] string connectionId,
        [Description("Collection name.")] string collection,
        [Description("Pipeline: an array of stages, or a string in Extended JSON or shell syntax.")] JsonElement pipeline,
        [Description("Database name; may be left out when the connection names one.")] string? database = null,
        [Description("Max documents (1-100).")] int limit = MongoReadLimits.DefaultLimit,
        CancellationToken cancellationToken = default) =>
        MongoToolRunner.RunAsync(
            _databaseConnectionStore, _mongoAudit, DatabaseAuditActions.MongoAggregate, connectionId,
            MongoToolRunner.Namespace(database, collection),
            row => _mongoReadService.AggregateAsync(
                row, database, collection, MongoToolRunner.Text(pipeline), limit, cancellationToken),
            page => page.Documents.Count,
            cancellationToken);
}
