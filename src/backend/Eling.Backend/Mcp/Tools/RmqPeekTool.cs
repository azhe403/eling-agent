using System.ComponentModel;
using System.Diagnostics;
using Eling.Backend.Database;
using Eling.Core.Audit;
using Eling.Core.Database;
using ModelContextProtocol.Server;

namespace Eling.Backend.Mcp.Tools;

/// <summary>
/// The <c>rmq_peek</c> read. It always requeues what it reads, so the queue is
/// left as it was, apart from the redelivered mark and possibly a new order.
/// </summary>
[McpServerToolType]
public sealed class RmqPeekTool
{
    private readonly IDatabaseConnectionStore _databaseStore;
    private readonly IRabbitMqManagementService _rabbitMqService;
    private readonly IAuditLogger _rmqAudit;

    public RmqPeekTool(
        IDatabaseConnectionStore store,
        IRabbitMqManagementService service,
        IAuditLogger audit)
    {
        _databaseStore = store;
        _rabbitMqService = service;
        _rmqAudit = audit;
    }

    [McpServerTool(Name = "rmq_peek"), Description("Read messages from a RabbitMQ queue. Every message is requeued, so it becomes redelivered and the queue order can change; nothing is removed. count: 1-50 (default 10); maxPayloadBytes: 1-65536 (default 4096), larger payloads are cut and flagged payloadTruncated.")]
    public async Task<object> PeekAsync(
        [Description("Connection id.")] string connectionId,
        [Description("Queue name.")] string queue,
        [Description("Virtual host; default \"/\".")] string vhost = "/",
        [Description("Messages to read, 1-50.")] int count = 10,
        [Description("Payload byte cap per message, 1-65536.")] int maxPayloadBytes = 4096,
        CancellationToken cancellationToken = default)
    {
        var row = RabbitMqConnectionGate.Require(
            await _databaseStore.FindAsync(connectionId, cancellationToken), "rmq_peek");
        var sw = Stopwatch.StartNew();
        try
        {
            var messages = await _rabbitMqService.PeekAsync(row, vhost, queue, count, maxPayloadBytes, cancellationToken);
            sw.Stop();
            await RabbitMqAudit.RecordAsync(_rmqAudit, DatabaseAuditActions.RmqPeek, connectionId,
                $"{vhost}/{queue}", AuditOutcome.Success, messages.Count, sw.ElapsedMilliseconds, cancellationToken);
            return new { Messages = messages };
        }
        catch (RabbitMqApiException ex)
        {
            sw.Stop();
            await RabbitMqAudit.RecordAsync(_rmqAudit, DatabaseAuditActions.RmqPeek, connectionId,
                $"{vhost}/{queue}", AuditOutcome.Error, null, sw.ElapsedMilliseconds, cancellationToken);
            throw new InvalidOperationException(ex.Detail);
        }
    }
}
