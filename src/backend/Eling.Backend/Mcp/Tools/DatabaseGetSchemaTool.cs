using System.ComponentModel;
using System.Diagnostics;
using Eling.Core.Audit;
using Eling.Core.Database;
using Eling.Core.Database.Mongo;
using Eling.Core.Database.Adapters;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Server;

namespace Eling.Backend.Mcp.Tools;

[McpServerToolType]
public sealed class DatabaseGetSchemaTool
{
    private readonly IDatabaseConnectionStore _databaseConnectionStore;
    private readonly IDatabaseReadService _databaseReadService;
    private readonly ILogger<DatabaseGetSchemaTool>? _logger;
    private readonly IAuditLogger? _audit;

    public DatabaseGetSchemaTool(
        IDatabaseConnectionStore store,
        IDatabaseReadService readService,
        ILogger<DatabaseGetSchemaTool>? logger = null,
        IAuditLogger? audit = null)
    {
        _databaseConnectionStore = store;
        _databaseReadService = readService;
        _logger = logger;
        _audit = audit;
    }

    [McpServerTool(Name = "db_get_schema"), Description("Get schema (tables/columns/FKs/indexes) for a registered database connection. A connection registered without a database is server-level: called without a database it returns the list of databases on the server (in Databases), and with a database it returns that database's tables. If the database cannot be reached, the last cached schema is returned with fromCache=true and cachedAt set.")]
    public async Task<DatabaseSchemaInfo> GetSchemaAsync(
        [Description("Connection id.")] string connectionId,
        [Description("Optional table name filter.")] string? tableName = null,
        [Description("Optional database name. Required for a server-level connection (one registered without a database) - call this without it first to see the databases.")] string? database = null,
        CancellationToken cancellationToken = default)
    {
        var row = await _databaseConnectionStore.FindAsync(connectionId, cancellationToken);
        if (row is null)
        {
            throw new KeyNotFoundException("connection not found");
        }
        if (row.Provider == DatabaseProvider.RabbitMq)
        {
            throw new InvalidOperationException(RabbitMqRequirement.NotSql(row, "use the rmq_* tools"));
        }
        if (row.Provider == DatabaseProvider.MongoDb)
        {
            throw new InvalidOperationException(MongoRequirement.NotSql(row));
        }
        if (row.Provider == DatabaseProvider.Redis)

        {
            throw new InvalidOperationException(RedisRequirement.NotSql(row, "use redis_scan"));
        }
        if (row.Provider == DatabaseProvider.Elasticsearch)
        {
            throw new InvalidOperationException(
                ElasticsearchRequirement.NotSql(row, "use es_mapping / es_search"));
        }

        var sw = Stopwatch.StartNew();
        try
        {
            var schema = await _databaseReadService.GetSchemaAsync(row, database, cancellationToken, preferCache: false);

            if (!string.IsNullOrWhiteSpace(tableName))
            {
                var filtered = schema.Tables.Where(t =>
                    string.Equals(t.Name, tableName, StringComparison.Ordinal)).ToList();
                schema = schema with { Tables = filtered };
            }
            sw.Stop();
            await (_audit?.RecordAsync(new AuditEvent
            {
                Trail = AuditTrail.Access,
                Category = AuditCategory.Database,
                Action = DatabaseAuditActions.GetSchema,
                Outcome = AuditOutcome.Success,
                Target = connectionId,
                Query = tableName,
                DurationMs = (int)sw.ElapsedMilliseconds,
                FromCache = schema.FromCache
            }, cancellationToken) ?? ValueTask.CompletedTask);
            return schema;
        }
        catch (DatabaseUnavailableException ex)
        {
            sw.Stop();
            _logger?.LogWarning(ex, "Schema failed for {Id}", connectionId);
            await (_audit?.RecordAsync(new AuditEvent
            {
                Trail = AuditTrail.Access,
                Category = AuditCategory.Database,
                Action = DatabaseAuditActions.GetSchema,
                Outcome = AuditOutcome.Error,
                Target = connectionId,
                Query = tableName,
                DurationMs = (int)sw.ElapsedMilliseconds
            }, cancellationToken) ?? ValueTask.CompletedTask);
            throw new InvalidOperationException($"schema failed: {ex.Reason}");
        }
        catch (Exception ex)
        {
            sw.Stop();
            _logger?.LogWarning(ex, "Schema failed for {Id}", connectionId);
            await (_audit?.RecordAsync(new AuditEvent
            {
                Trail = AuditTrail.Access,
                Category = AuditCategory.Database,
                Action = DatabaseAuditActions.GetSchema,
                Outcome = AuditOutcome.Error,
                Target = connectionId,
                Query = tableName,
                DurationMs = (int)sw.ElapsedMilliseconds
            }, cancellationToken) ?? ValueTask.CompletedTask);

            // The agent gets the category, never the provider's own words: a
            // MySQL failure reads "Access denied for user 'root'@'10.0.0.5'" and
            // names the account. The agent's boundary (the DB connection design
            // spec, section 4.2) forbids a credential in an error message as
            // firmly as it forbids one in a result.
            throw new InvalidOperationException("schema failed");
        }
    }

}
