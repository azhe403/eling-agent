using System.ComponentModel;
using System.Diagnostics;
using Eling.Backend.Database;
using Eling.Core.Audit;
using Eling.Core.Database;
using ModelContextProtocol.Server;

namespace Eling.Backend.Mcp.Tools;

/// <summary>The <c>rmq_list</c> read: vhosts, or the queues or exchanges of one vhost.</summary>
[McpServerToolType]
public sealed class RmqListTool
{
    private readonly IDatabaseConnectionStore _databaseStore;
    private readonly IRabbitMqManagementService _rabbitMqService;
    private readonly IAuditLogger _rmqAudit;

    public RmqListTool(
        IDatabaseConnectionStore store,
        IRabbitMqManagementService service,
        IAuditLogger audit)
    {
        _databaseStore = store;
        _rabbitMqService = service;
        _rmqAudit = audit;
    }

    [McpServerTool(Name = "rmq_list"), Description("List RabbitMQ vhosts, or the queues or exchanges of one vhost (read-only). kind: vhosts, queues or exchanges; vhost defaults to \"/\" and is ignored for vhosts.")]
    public async Task<object> ListAsync(
        [Description("Connection id.")] string connectionId,
        [Description("What to list: vhosts, queues or exchanges.")] string kind,
        [Description("Virtual host for queues or exchanges; default \"/\".")] string vhost = "/",
        CancellationToken cancellationToken = default)
    {
        var row = RabbitMqConnectionGate.Require(
            await _databaseStore.FindAsync(connectionId, cancellationToken), "rmq_list");
        var normalized = (kind ?? string.Empty).Trim().ToLowerInvariant();
        var sw = Stopwatch.StartNew();
        try
        {
            object items = normalized switch
            {
                "vhosts" => await _rabbitMqService.ListVhostsAsync(row, cancellationToken),
                "queues" => await _rabbitMqService.ListQueuesAsync(row, vhost, cancellationToken),
                "exchanges" => await _rabbitMqService.ListExchangesAsync(row, vhost, cancellationToken),
                _ => throw new ArgumentException("kind must be vhosts, queues or exchanges."),
            };
            sw.Stop();
            await RabbitMqAudit.RecordAsync(_rmqAudit, DatabaseAuditActions.RmqList, connectionId,
                normalized == "vhosts" ? null : vhost, AuditOutcome.Success, null, sw.ElapsedMilliseconds, cancellationToken);
            return new { Kind = normalized, Items = items };
        }
        catch (RabbitMqApiException ex)
        {
            sw.Stop();
            await RabbitMqAudit.RecordAsync(_rmqAudit, DatabaseAuditActions.RmqList, connectionId,
                vhost, AuditOutcome.Error, null, sw.ElapsedMilliseconds, cancellationToken);
            throw new InvalidOperationException(ex.Detail);
        }
    }
}
