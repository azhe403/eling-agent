using System.Text.Json;
using System.Text.Json.Serialization;

using Eling.Core.Approval;
using Eling.Core.Database;
using Eling.Core.Serialization;

namespace Eling.Backend.Approval;

/// <summary>
/// Binds the Redis mutation pipeline's approval gate to the shared tool-approval
/// queue: one <see cref="RedisApprovalRequest"/> becomes one queued
/// <see cref="ToolApprovalRequest"/> of kind <see cref="ToolApprovalKind.Redis"/>,
/// and the queue's answer maps back to the pipeline's three-flag outcome.
///
/// <para>
/// The operation name is passed through unchanged (<c>redis.set</c>,
/// <c>redis.expire</c>, <c>redis.delete</c>) so a grant matches it exactly. The
/// Redis-specific fields travel in the payload as JSON, never as columns of the
/// queue: the store is shared with other tool families and only the dashboard
/// for this kind reads them.
/// </para>
/// </summary>
public sealed class SharedRedisApprovalGate : IRedisApprovalGate
{
    /// <summary>
    /// The payload is written with nulls dropped: a field that does not apply to
    /// the operation (no value preview for an expire, no TTL for a persist) is
    /// absent rather than null, so the card renders only what was asked.
    /// </summary>
    private static readonly JsonSerializerOptions PayloadOptions = new(JsonDefaults.Shared)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly IToolApprovalGate _gate;
    private readonly TimeProvider _time;

    public SharedRedisApprovalGate(IToolApprovalGate gate, TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(gate);
        ArgumentNullException.ThrowIfNull(time);
        _gate = gate;
        _time = time;
    }

    public async Task<RedisApprovalOutcome> RequestAsync(
        RedisApprovalRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        // The store's Create does not stamp the heartbeat, and a request filed
        // without one would read as stale immediately: the adapter stamps both.
        var now = _time.GetUtcNow();

        var queued = new ToolApprovalRequest(
            Id: Ulid.NewUlid().ToString().ToLowerInvariant(),
            Kind: ToolApprovalKind.Redis,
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
            RequesterId: RequesterId());

        var outcome = await _gate.RequestAsync(queued, ct);
        return Map(outcome);
    }

    /// <summary>
    /// The identity of the process filing the request. The approval file is
    /// shared by every process on the machine, so the claim check compares
    /// this value rather than trusting that a ULID stayed secret.
    /// </summary>
    private static string RequesterId() => $"pid:{Environment.ProcessId}";

    /// <summary>
    /// The queue's answer in the pipeline's terms: a denial and an expiry both
    /// mean "did not run", but the pipeline reports them differently.
    /// </summary>
    private static RedisApprovalOutcome Map(ToolApprovalOutcome outcome)
    {
        if (outcome.Approved) return new RedisApprovalOutcome(true, outcome.Auto, false);
        return outcome.Expired
            ? new RedisApprovalOutcome(false, false, true)
            : new RedisApprovalOutcome(false, false, false);
    }

    private static string PayloadFor(RedisApprovalRequest request) => JsonSerializer.Serialize(
        new RedisPayload(
            request.Database.Value,
            request.Key,
            request.ValuePreview,
            request.TtlSeconds,
            request.Persist),
        PayloadOptions);

    /// <summary>
    /// The Redis fields the Approvals page renders, camelCased by
    /// <see cref="JsonDefaults.Shared"/>.
    /// </summary>
    private sealed record RedisPayload(
        int Database,
        string Key,
        string? ValuePreview,
        int? TtlSeconds,
        bool Persist);
}
