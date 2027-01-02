using System.ComponentModel;
using Eling.Core.Audit;
using Eling.Core.Database;
using Eling.Core.Database.Mongo;
using ModelContextProtocol.Server;

namespace Eling.Backend.Mcp.Tools;

/// <summary>The <c>mongo_inspect</c> read.</summary>
[McpServerToolType]
public sealed class MongoInspectTool
{
    private readonly IDatabaseConnectionStore _databaseConnectionStore;
    private readonly IMongoReadService _mongoReadService;
    private readonly IAuditLogger _mongoAudit;

    public MongoInspectTool(
        IDatabaseConnectionStore store,
        IMongoReadService readService,
        IAuditLogger audit)
    {
        _databaseConnectionStore = store;
        _mongoReadService = readService;
        _mongoAudit = audit;
    }

    [McpServerTool(Name = "mongo_inspect"), Description("Inspect one MongoDB collection: estimated document count and sizes, indexes, and the fields and types seen in a random sample of 100 documents (read-only).")]
    public Task<MongoCollectionDetail> InspectAsync(
        [Description("Connection id.")] string connectionId,
        [Description("Collection name.")] string collection,
        [Description("Database name; may be left out when the connection names one.")] string? database = null,
        CancellationToken cancellationToken = default) =>
        MongoToolRunner.RunAsync(
            _databaseConnectionStore, _mongoAudit, DatabaseAuditActions.MongoInspect, connectionId,
            MongoToolRunner.Namespace(database, collection),
            row => _mongoReadService.GetCollectionAsync(row, database, collection, cancellationToken),
            _ => null,
            cancellationToken);
}
