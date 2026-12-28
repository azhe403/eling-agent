using System.ComponentModel;
using System.Diagnostics;
using Eling.Backend.Database;
using Eling.Core.Audit;
using Eling.Core.Database;
using ModelContextProtocol.Server;

namespace Eling.Backend.Mcp.Tools;

/// <summary>The <c>rmq_inspect</c> read: one queue's counts, consumers, arguments and bindings.</summary>
[McpServerToolType]
public sealed class RmqInspectTool
{
    private readonly IDatabaseConnectionStore _databaseStore;
    private readonly IRabbitMqManagementService _rabbitMqService;
    private readonly IAuditLogger _rmqAudit;

    public RmqInspectTool(
        IDatabaseConnectionStore store,
        IRabbitMqManagementService service,
        IAuditLogger audit)
    {
        _databaseStore = store;
        _rabbitMqService = service;
        _rmqAudit = audit;
    }

    [McpServerTool(Name = "rmq_inspect"), Description("Inspect one RabbitMQ queue (read-only): message count, ready and unacknowledged counts, consumers, declared arguments and the bindings that route to it. vhost defaults to \"/\".")]
    public async Task<RabbitMqQueueDetail> InspectAsync(
        [Description("Connection id.")] string connectionId,
        [Description("Queue name.")] string queue,
        [Description("Virtual host; default \"/\".")] string vhost = "/",
        CancellationToken cancellationToken = default)
    {
        var row = RabbitMqConnectionGate.Require(
            await _databaseStore.FindAsync(connectionId, cancellationToken), "rmq_inspect");
        var sw = Stopwatch.StartNew();
        try
        {
            var detail = await _rabbitMqService.InspectQueueAsync(row, vhost, queue, cancellationToken);
            sw.Stop();
            await RabbitMqAudit.RecordAsync(_rmqAudit, DatabaseAuditActions.RmqInspect, connectionId,
                $"{vhost}/{queue}", AuditOutcome.Success, detail.Bindings.Count, sw.ElapsedMilliseconds, cancellationToken);
            return detail;
        }
        catch (RabbitMqApiException ex)
        {
            sw.Stop();
            await RabbitMqAudit.RecordAsync(_rmqAudit, DatabaseAuditActions.RmqInspect, connectionId,
                $"{vhost}/{queue}", AuditOutcome.Error, null, sw.ElapsedMilliseconds, cancellationToken);
            throw new InvalidOperationException(ex.Detail);
        }
    }
}
