using System.ComponentModel;
using System.Diagnostics;
using Eling.Backend.Database;
using Eling.Core.Audit;
using Eling.Core.Database;
using Eling.Core.Notifications;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Server;

namespace Eling.Backend.Mcp.Tools;

/// <summary>
/// The <c>rmq_consume</c> read that removes messages. Read-only refuses first, then
/// the consume permission, then the argument checks; a person is asked before any
/// message leaves the queue, and the connection is re-read after the answer. The
/// audit records the queue and the count, never a payload.
/// </summary>
[McpServerToolType]
public sealed class RmqConsumeTool
{
    private readonly IDatabaseConnectionStore _databaseStore;
    private readonly IRabbitMqManagementService _rabbitMqService;
    private readonly IRabbitMqApprovalGate _rabbitMqApproval;
    private readonly IAuditLogger _rabbitMqAudit;
    private readonly INotificationPublisher? _notifications;
    private readonly ILogger<RmqConsumeTool>? _logger;

    public RmqConsumeTool(
        IDatabaseConnectionStore store,
        IRabbitMqManagementService service,
        IRabbitMqApprovalGate approval,
        IAuditLogger audit,
        INotificationPublisher? notifications = null,
        ILogger<RmqConsumeTool>? logger = null)
    {
        _databaseStore = store;
        _rabbitMqService = service;
        _rabbitMqApproval = approval;
        _rabbitMqAudit = audit;
        _notifications = notifications;
        _logger = logger;
    }

    [McpServerTool(Name = "rmq_consume"), Description("REMOVES up to count messages (1-10, default 1) from a RabbitMQ queue. The messages are gone from the broker: the service that reads this queue will never receive them. Use rmq_peek to look without removing. Needs the connection's consume permission and a person's approval (a consume is never auto-allowed). maxPayloadBytes: 1-65536 (default 4096); larger payloads are cut and flagged payloadTruncated.")]
    public async Task<object> ConsumeAsync(
        [Description("Connection id.")] string connectionId,
        [Description("Queue name.")] string queue,
        [Description("Why these messages must be removed; shown to the approver.")] string reason,
        [Description("Virtual host; default \"/\".")] string vhost = "/",
        [Description("Messages to remove, 1-10 (default 1).")] int count = 1,
        [Description("Payload byte cap per message, 1-65536 (default 4096).")] int maxPayloadBytes = 4096,
        CancellationToken cancellationToken = default)
    {
        var row = RabbitMqConnectionGate.Require(
            await _databaseStore.FindAsync(connectionId, cancellationToken), "rmq_consume");
        var target = $"{vhost}/{queue}";
        var sw = Stopwatch.StartNew();

        // Read-only refuses first: no permission is read and no person is asked.
        if (row.ReadOnly)
        {
            await RecordAsync(connectionId, target, AuditOutcome.Denied, sw);
            throw new InvalidOperationException("connection is read-only; consume is refused");
        }

        if (!row.AllowRabbitMqConsume)
        {
            await RecordAsync(connectionId, target, AuditOutcome.Denied, sw);
            throw new InvalidOperationException(RabbitMqRequirement.ConsumeNotPermitted);
        }

        RabbitMqManagementService.ValidateReadLimits(count, maxPayloadBytes, RabbitMqManagementService.MaxConsumeCount);
        if (string.IsNullOrWhiteSpace(vhost)) throw new ArgumentException("vhost must not be blank.");
        if (string.IsNullOrWhiteSpace(queue)) throw new ArgumentException("queue must not be blank.");

        var approval = await _rabbitMqApproval.RequestAsync(new RabbitMqApprovalRequest(
            RabbitMqApprovalOperations.Consume,
            row.Id,
            row.Name,
            row.Environment,
            vhost,
            queue,
            null,
            count,
            reason), cancellationToken);
        if (!approval.Approved)
        {
            await RecordAsync(connectionId, target, AuditOutcome.Denied, sw);
            throw new InvalidOperationException(RabbitMqConnectionGate.ApprovalRefusal(approval));
        }

        // The connection may have changed while a person was deciding: re-read it before removing anything.
        var fresh = RabbitMqConnectionGate.Require(
            await _databaseStore.FindAsync(connectionId, cancellationToken), "rmq_consume");
        if (fresh.ReadOnly || !fresh.AllowRabbitMqConsume)
        {
            await RecordAsync(connectionId, target, AuditOutcome.Denied, sw);
            throw new InvalidOperationException(fresh.ReadOnly
                ? "connection is read-only; consume is refused"
                : RabbitMqRequirement.ConsumeNotPermitted);
        }

        try
        {
            var messages = await _rabbitMqService.ConsumeAsync(fresh, vhost, queue, count, maxPayloadBytes, cancellationToken);
            sw.Stop();
            await RabbitMqAudit.RecordAsync(_rabbitMqAudit, DatabaseAuditActions.RmqConsume, connectionId,
                target, AuditOutcome.Success, messages.Count, sw.ElapsedMilliseconds, cancellationToken);
            if (approval.Auto)
            {
                await RabbitMqWriteNotice.PublishAsync(_notifications, _logger, "rmq_consume", fresh.Name, vhost,
                    $"queue {queue}", $"removed {messages.Count} message(s)", cancellationToken);
            }
            return new { Messages = messages };

        }
        catch (RabbitMqApiException ex)
        {
            sw.Stop();
            await RabbitMqAudit.RecordAsync(_rabbitMqAudit, DatabaseAuditActions.RmqConsume, connectionId,
                target, AuditOutcome.Error, null, sw.ElapsedMilliseconds, cancellationToken);
            if (approval.Auto)
            {
                await RabbitMqWriteNotice.PublishAsync(_notifications, _logger, "rmq_consume", fresh.Name, vhost,
                    $"queue {queue}", "failed", CancellationToken.None);
            }
            throw new InvalidOperationException(ex.Detail);

        }
    }

    private ValueTask RecordAsync(string connectionId, string target, AuditOutcome outcome, Stopwatch sw)
    {
        sw.Stop();
        return RabbitMqAudit.RecordAsync(_rabbitMqAudit, DatabaseAuditActions.RmqConsume, connectionId,
            target, outcome, null, sw.ElapsedMilliseconds, CancellationToken.None);
    }
}
