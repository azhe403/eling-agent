using Eling.Core.Audit;

namespace Eling.Backend.Database;

/// <summary>
/// One access-trail entry per RabbitMQ call. The query carries the vhost and the
/// queue or exchange only, never a payload, a credential or a routing argument.
/// </summary>
public static class RabbitMqAudit
{
    public static ValueTask RecordAsync(
        IAuditLogger audit,
        string action,
        string connectionId,
        string? query,
        AuditOutcome outcome,
        int? resultCount,
        long elapsedMs,
        CancellationToken ct,
        string? actor = null) =>
        audit.RecordAsync(new AuditEvent
        {
            Trail = AuditTrail.Access,
            Category = AuditCategory.Database,
            Action = action,
            Actor = actor ?? AuditActor.Unknown.Actor,
            Outcome = outcome,
            Target = connectionId,
            Query = query,
            ResultCount = resultCount,
            DurationMs = (int)Math.Min(elapsedMs, int.MaxValue),
        }, ct);
}
