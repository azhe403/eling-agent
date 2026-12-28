using System.ComponentModel;
using System.Diagnostics;
using Eling.Backend.Database;
using Eling.Backend.Database;
using Eling.Core.Audit;
using Eling.Core.Database;
using Eling.Core.Notifications;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Server;

namespace Eling.Backend.Mcp.Tools;

/// <summary>
/// The <c>rmq_publish</c> write. Read-only refuses first, then the connection's
/// publish permission, then the argument checks; only then is a person (or an
/// auto-allow grant) asked, and the connection is re-read before the send.
/// The audit records the target and the outcome, never the payload.
/// </summary>
[McpServerToolType]
public sealed class RmqPublishTool
{
    private readonly IDatabaseConnectionStore _databaseStore;
    private readonly IRabbitMqManagementService _rabbitMqService;
    private readonly IRabbitMqApprovalGate _rabbitMqApproval;
    private readonly IAuditLogger _rabbitMqAudit;
    private readonly INotificationPublisher? _notifications;
    private readonly ILogger<RmqPublishTool>? _logger;

    public RmqPublishTool(
        IDatabaseConnectionStore store,
        IRabbitMqManagementService service,
        IRabbitMqApprovalGate approval,
        IAuditLogger audit,
        INotificationPublisher? notifications = null,
        ILogger<RmqPublishTool>? logger = null)
    {
        _databaseStore = store;
        _rabbitMqService = service;
        _rabbitMqApproval = approval;
        _rabbitMqAudit = audit;
        _notifications = notifications;
        _logger = logger;
    }

    [McpServerTool(Name = "rmq_publish"), Description("Publish one JSON message to a RabbitMQ queue (give queue) or to an exchange (give exchange and routingKey); give exactly one of them. Needs the connection's publish permission, and a person's approval unless an auto-allow grant covers rmq.publish. Returns routed: false when no queue matched, so the broker dropped the message. Payload: valid JSON, at most 64 KB.")]
    public async Task<RabbitMqPublishResult> PublishAsync(
        [Description("Connection id.")] string connectionId,
        [Description("JSON message body, as text.")] string payload,
        [Description("Why this publish is needed; shown to the approver.")] string reason,
        [Description("Virtual host; default \"/\".")] string vhost = "/",
        [Description("Target queue name. Use this or exchange, not both.")] string? queue = null,
        [Description("Target exchange name. Use this or queue, not both.")] string? exchange = null,
        [Description("Routing key for an exchange target.")] string? routingKey = null,
        CancellationToken cancellationToken = default)
    {
        var row = RabbitMqConnectionGate.Require(
            await _databaseStore.FindAsync(connectionId, cancellationToken), "rmq_publish");
        var hasQueue = !string.IsNullOrWhiteSpace(queue);
        var hasExchange = !string.IsNullOrWhiteSpace(exchange);
        var target = $"{vhost}/{(hasQueue ? queue : exchange)}";
        var sw = Stopwatch.StartNew();

        // Read-only refuses first: no permission is read and no person is asked.
        if (row.ReadOnly)
        {
            await RecordAsync(connectionId, target, AuditOutcome.Denied, sw);
            throw new InvalidOperationException("connection is read-only; publish is refused");
        }

        if (!row.AllowRabbitMqPublish)
        {
            await RecordAsync(connectionId, target, AuditOutcome.Denied, sw);
            throw new InvalidOperationException(RabbitMqRequirement.PublishNotPermitted);
        }

        if (hasQueue == hasExchange)
        {
            throw new ArgumentException("give exactly one of queue or exchange.");
        }

        RabbitMqManagementService.ValidateJsonPayload(payload);

        var approval = await _rabbitMqApproval.RequestAsync(new RabbitMqApprovalRequest(
            RabbitMqApprovalOperations.Publish,
            row.Id,
            row.Name,
            row.Environment,
            vhost,
            hasQueue ? queue! : exchange!,
            RabbitMqPayloadPreview.Cap(payload),

            null,
            reason), cancellationToken);
        if (!approval.Approved)
        {
            await RecordAsync(connectionId, target, AuditOutcome.Denied, sw);
            throw new InvalidOperationException(RabbitMqConnectionGate.ApprovalRefusal(approval));
        }

        // The connection may have changed while a person was deciding: re-read it before sending.
        var fresh = RabbitMqConnectionGate.Require(
            await _databaseStore.FindAsync(connectionId, cancellationToken), "rmq_publish");
        if (fresh.ReadOnly || !fresh.AllowRabbitMqPublish)
        {
            await RecordAsync(connectionId, target, AuditOutcome.Denied, sw);
            throw new InvalidOperationException(fresh.ReadOnly
                ? "connection is read-only; publish is refused"
                : RabbitMqRequirement.PublishNotPermitted);
        }

        try
        {
            var result = hasQueue
                ? await _rabbitMqService.PublishToQueueAsync(fresh, vhost, queue!, payload, cancellationToken)
                : await _rabbitMqService.PublishToExchangeAsync(fresh, vhost, exchange!, routingKey ?? string.Empty, payload, cancellationToken);
            sw.Stop();
            await RabbitMqAudit.RecordAsync(_rabbitMqAudit, DatabaseAuditActions.RmqPublish, connectionId,
                target, AuditOutcome.Success, result.Routed ? 1 : 0, sw.ElapsedMilliseconds, cancellationToken);
            // Only a write that ran under a grant is announced: a person's approval was seen already.
            if (approval.Auto)
            {
                await RabbitMqWriteNotice.PublishAsync(_notifications, _logger, "rmq_publish", fresh.Name, vhost,
                    hasQueue ? $"queue {queue}" : $"exchange {exchange}",
                    result.Routed ? "routed" : "not routed", cancellationToken);
            }
            return result;
        }
        catch (RabbitMqApiException ex)
        {
            sw.Stop();
            await RabbitMqAudit.RecordAsync(_rabbitMqAudit, DatabaseAuditActions.RmqPublish, connectionId,
                target, AuditOutcome.Error, null, sw.ElapsedMilliseconds, cancellationToken);
            if (approval.Auto)
            {
                await RabbitMqWriteNotice.PublishAsync(_notifications, _logger, "rmq_publish", fresh.Name, vhost,
                    hasQueue ? $"queue {queue}" : $"exchange {exchange}", "failed", CancellationToken.None);
            }
            throw new InvalidOperationException(ex.Detail);
        }

    }

    private ValueTask RecordAsync(string connectionId, string target, AuditOutcome outcome, Stopwatch sw)
    {
        sw.Stop();
        return RabbitMqAudit.RecordAsync(_rabbitMqAudit, DatabaseAuditActions.RmqPublish, connectionId,
            target, outcome, null, sw.ElapsedMilliseconds, CancellationToken.None);
    }
}
