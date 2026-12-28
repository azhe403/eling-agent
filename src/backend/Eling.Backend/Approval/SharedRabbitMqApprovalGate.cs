using System.Text.Json;
using System.Text.Json.Serialization;

using Eling.Core.Approval;
using Eling.Core.Database;
using Eling.Core.Serialization;

namespace Eling.Backend.Approval;

/// <summary>
/// Binds the RabbitMQ write tools' approval gate to the shared tool-approval
/// queue as kind <see cref="ToolApprovalKind.RabbitMq"/>. The operation name passes
/// through unchanged so a grant matches it; the RabbitMQ fields travel in the
/// payload, and nothing here reaches the audit trail.
/// </summary>
public sealed class SharedRabbitMqApprovalGate : IRabbitMqApprovalGate
{
    private static readonly JsonSerializerOptions PayloadOptions = new(JsonDefaults.Shared)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly IToolApprovalGate _gate;
    private readonly TimeProvider _time;

    public SharedRabbitMqApprovalGate(IToolApprovalGate gate, TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(gate);
        ArgumentNullException.ThrowIfNull(time);
        _gate = gate;
        _time = time;
    }

    public async Task<RabbitMqApprovalOutcome> RequestAsync(
        RabbitMqApprovalRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        // The store does not stamp the heartbeat; a request filed without one reads as stale.
        var now = _time.GetUtcNow();

        var queued = new ToolApprovalRequest(
            Id: Ulid.NewUlid().ToString().ToLowerInvariant(),
            Kind: ToolApprovalKind.RabbitMq,
            Operation: request.Operation,
            ConnectionId: request.ConnectionId,
            ConnectionName: request.ConnectionName,
            Environment: request.Environment,
            Reason: request.Reason,
            Payload: PayloadFor(request),
            Status: ToolApprovalStatus.Pending,
            CreatedAt: now,
            HeartbeatAt: now,
            DecidedAt: null,
            Approval: null,
            RequesterId: $"pid:{Environment.ProcessId}");

        var outcome = await _gate.RequestAsync(queued, ct);
        if (outcome.Approved) return new RabbitMqApprovalOutcome(true, outcome.Auto, false);
        return new RabbitMqApprovalOutcome(false, false, outcome.Expired);
    }

    private static string PayloadFor(RabbitMqApprovalRequest request) => JsonSerializer.Serialize(
        new RabbitMqPayload(request.Vhost, request.Target, request.ValuePreview, request.Count),
        PayloadOptions);

    private sealed record RabbitMqPayload(
        string Vhost,
        string Target,
        string? ValuePreview,
        int? Count);
}
