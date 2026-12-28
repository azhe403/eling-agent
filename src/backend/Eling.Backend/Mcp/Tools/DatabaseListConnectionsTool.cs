using System.ComponentModel;
using System.Diagnostics;
using Eling.Backend.Dtos;
using Eling.Core.Audit;
using Eling.Core.Database;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Server;

namespace Eling.Backend.Mcp.Tools;

[McpServerToolType]
public sealed class DatabaseListConnectionsTool
{
    private readonly IDatabaseConnectionStore _databaseConnectionStore;
    private readonly AppSettingsConnectionScanner? _appSettingsConnectionScanner;
    private readonly ILogger<DatabaseListConnectionsTool>? _logger;
    private readonly IAuditLogger? _audit;

    public DatabaseListConnectionsTool(
        IDatabaseConnectionStore store,
        AppSettingsConnectionScanner? scanner = null,
        ILogger<DatabaseListConnectionsTool>? logger = null,
        IAuditLogger? audit = null)
    {
        _databaseConnectionStore = store;
        _appSettingsConnectionScanner = scanner;
        _logger = logger;
        _audit = audit;
    }

    [McpServerTool(Name = "db_list_connections"), Description("List registered database connections (identity only, no credentials) PLUS any connections found in the workspace appsettings*.json files that are not yet registered (Unimported). Run db_import_connections for the approved unimported keys to register them. Detect is read-only and runs automatically here so unimported connections are never missed. When Unimported is non-empty, offer the user options (import all / selected / skip) before importing; never auto-import.")]
    public async Task<McpConnectionsOverview> ListAsync(CancellationToken cancellationToken = default)
    {
        var sw = Stopwatch.StartNew();
        var rows = await _databaseConnectionStore.ListAsync(cancellationToken);
        // Details is deliberately left null here: it carries the host and the
        // user name, and the agent boundary (see the DB connection design
        // spec, section 4.2) never carries credentials.
        var registered = rows.Select(c => new DatabaseConnectionView(
            c.Id,
            c.Name,
            c.Provider,
            c.Environment,
            !string.IsNullOrWhiteSpace(c.ConnectionString),
            c.AllowAgentMutations,
            c.RequireApprovalForMutations,
            c.CreatedAt,
            c.LastConnectedAt,
            Details: null,
            AllowRedisSet: c.AllowRedisSet,
            AllowRedisExpire: c.AllowRedisExpire,
            AllowRedisDelete: c.AllowRedisDelete,
            Group: c.Group,
            ReadOnly: c.ReadOnly,
            AllowAgentInsert: c.AllowAgentInsert,
            AllowAgentUpdate: c.AllowAgentUpdate,
            AllowAgentDelete: c.AllowAgentDelete,
            AllowAgentDdl: c.AllowAgentDdl,
            AllowAgentDrop: c.AllowAgentDrop,
            AllowRabbitMqPublish: c.AllowRabbitMqPublish,
            AllowRabbitMqConsume: c.AllowRabbitMqConsume)).ToList();


        var unimported = new List<McpDetectedCandidate>();
        if (_appSettingsConnectionScanner is not null)
        {
            try
            {
                var detected = _appSettingsConnectionScanner.Scan();
                var registeredNames = new HashSet<string>(rows.Select(r => r.Name), StringComparer.OrdinalIgnoreCase);
                for (var i = 0; i < detected.Count; i++)
                {
                    var d = detected[i];
                    if (registeredNames.Contains(d.Name)) continue;
                    unimported.Add(new McpDetectedCandidate(
                        i + 1,
                        d.SettingsKey,
                        d.Name,
                        d.Provider,
                        d.RejectionReason,
                        d.SourceFile));
                }
            }
            catch (Exception ex)
            {
                _logger?.LogWarning(ex, "Detect failed while listing connections");
            }
        }

        sw.Stop();
        await (_audit?.RecordAsync(new AuditEvent
        {
            Trail = AuditTrail.Access,
            Category = AuditCategory.Database,
            Action = DatabaseAuditActions.ListConnections,
            Outcome = AuditOutcome.Success,
            ResultCount = rows.Count,
            DurationMs = (int)sw.ElapsedMilliseconds
        }, cancellationToken) ?? ValueTask.CompletedTask);

        return new McpConnectionsOverview(registered, unimported);
    }
}