using System.ComponentModel;
using System.Text.Json;
using Eling.Core.Audit;
using Eling.Core.Database;
using Eling.Core.Database.Mongo;
using ModelContextProtocol.Server;

namespace Eling.Backend.Mcp.Tools;

/// <summary>The <c>mongo_find</c> read.</summary>
[McpServerToolType]
public sealed class MongoFindTool
{
    private readonly IDatabaseConnectionStore _databaseConnectionStore;
    private readonly IMongoReadService _mongoReadService;
    private readonly IAuditLogger _mongoAudit;

    public MongoFindTool(
        IDatabaseConnectionStore store,
        IMongoReadService readService,
        IAuditLogger audit)
    {
        _databaseConnectionStore = store;
        _mongoReadService = readService;
        _mongoAudit = audit;
    }

    [McpServerTool(Name = "mongo_find"), Description("Find documents in a MongoDB collection (read-only). Clauses are JSON objects, or a string in Extended JSON or shell syntax. Returns up to 100 documents and whether more follow.")]
    public Task<MongoDocumentPage> FindAsync(
        [Description("Connection id.")] string connectionId,
        [Description("Collection name.")] string collection,
        [Description("Database name; may be left out when the connection names one.")] string? database = null,
        [Description("Query filter; omit to match everything.")] JsonElement? filter = null,
        [Description("Projection (optional).")] JsonElement? projection = null,
        [Description("Sort, e.g. {\"createdAt\": -1} (optional).")] JsonElement? sort = null,
        [Description("Documents to skip.")] int skip = 0,
        [Description("Max documents (1-100).")] int limit = MongoReadLimits.DefaultLimit,
        CancellationToken cancellationToken = default) =>
        MongoToolRunner.RunAsync(
            _databaseConnectionStore, _mongoAudit, DatabaseAuditActions.MongoFind, connectionId,
            MongoToolRunner.Namespace(database, collection),
            row => _mongoReadService.FindAsync(
                row,
                new MongoFindRequest(
                    database,
                    collection,
                    MongoToolRunner.Text(filter),
                    MongoToolRunner.Text(projection),
                    MongoToolRunner.Text(sort),
                    skip,
                    limit),
                cancellationToken),
            page => page.Documents.Count,
            cancellationToken);
}
