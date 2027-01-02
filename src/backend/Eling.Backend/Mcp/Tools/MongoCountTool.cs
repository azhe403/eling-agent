using System.ComponentModel;
using System.Text.Json;
using Eling.Core.Audit;
using Eling.Core.Database;
using Eling.Core.Database.Mongo;
using ModelContextProtocol.Server;

namespace Eling.Backend.Mcp.Tools;

/// <summary>The <c>mongo_count</c> read.</summary>
[McpServerToolType]
public sealed class MongoCountTool
{
    private readonly IDatabaseConnectionStore _databaseConnectionStore;
    private readonly IMongoReadService _mongoReadService;
    private readonly IAuditLogger _mongoAudit;

    public MongoCountTool(
        IDatabaseConnectionStore store,
        IMongoReadService readService,
        IAuditLogger audit)
    {
        _databaseConnectionStore = store;
        _mongoReadService = readService;
        _mongoAudit = audit;
    }

    [McpServerTool(Name = "mongo_count"), Description("Count the documents of a MongoDB collection that match a filter (read-only).")]
    public Task<long> CountAsync(
        [Description("Connection id.")] string connectionId,
        [Description("Collection name.")] string collection,
        [Description("Database name; may be left out when the connection names one.")] string? database = null,
        [Description("Query filter: a JSON object, or a string in Extended JSON or shell syntax; omit to count everything.")] JsonElement? filter = null,
        CancellationToken cancellationToken = default) =>
        MongoToolRunner.RunAsync(
            _databaseConnectionStore, _mongoAudit, DatabaseAuditActions.MongoCount, connectionId,
            MongoToolRunner.Namespace(database, collection),
            row => _mongoReadService.CountAsync(row, database, collection, MongoToolRunner.Text(filter), cancellationToken),
            count => (int)Math.Min(count, int.MaxValue),
            cancellationToken);
}
