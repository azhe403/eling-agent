using System.ComponentModel;
using Eling.Core.Audit;
using Eling.Core.Database;
using Eling.Core.Database.Mongo;
using ModelContextProtocol.Server;

namespace Eling.Backend.Mcp.Tools;

/// <summary>The <c>mongo_list</c> read.</summary>
[McpServerToolType]
public sealed class MongoListTool
{
    private readonly IDatabaseConnectionStore _databaseConnectionStore;
    private readonly IMongoReadService _mongoReadService;
    private readonly IAuditLogger _mongoAudit;

    public MongoListTool(
        IDatabaseConnectionStore store,
        IMongoReadService readService,
        IAuditLogger audit)
    {
        _databaseConnectionStore = store;
        _mongoReadService = readService;
        _mongoAudit = audit;
    }

    [McpServerTool(Name = "mongo_list"), Description("List the databases of a MongoDB connection, or the collections of one database (read-only).")]
    public async Task<object> ListAsync(
        [Description("Connection id.")] string connectionId,
        [Description("Database whose collections to list; omit to list the databases.")] string? database = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(database))
        {
            var databases = await MongoToolRunner.RunAsync(
                _databaseConnectionStore, _mongoAudit, DatabaseAuditActions.MongoList, connectionId, null,
                row => _mongoReadService.ListDatabasesAsync(row, cancellationToken),
                names => names.Count,
                cancellationToken);
            return new { Databases = databases };
        }

        var collections = await MongoToolRunner.RunAsync(
            _databaseConnectionStore, _mongoAudit, DatabaseAuditActions.MongoList, connectionId, database,
            row => _mongoReadService.ListCollectionsAsync(row, database, cancellationToken),
            items => items.Count,
            cancellationToken);
        return new { Database = database, Collections = collections };
    }
}
