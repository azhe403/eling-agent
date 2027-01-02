using Eling.Core.Approval;
using Eling.Core.Audit;
using Eling.Core.Database;
using Eling.Core.Database.Mongo;
using Eling.Core.Database.Writes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace Eling.Backend.Endpoints;

/// <summary>
/// The dashboard's REST surface for the shared tool-approval queue: the
/// waiting requests, the active auto-allow grants and the machine-wide wait
/// limit, plus the decisions a person makes on them.
///
/// <para>
/// The queue is <see cref="IToolApprovalStore"/>; this file only turns HTTP
/// into store calls. A refusal names its reason and changes nothing, and every
/// recorded decision writes one audit entry on the change trail.
/// </para>
/// </summary>
public static class ToolApprovalEndpoints
{
    private const string ApproveAction = "db_approval.approve";
    private const string DenyAction = "db_approval.deny";
    private const string GrantAction = "db_approval.grant";
    private const string RevokeAction = "db_approval.revoke";

    /// <summary>Who a dashboard decision is recorded as, like every other dashboard write.</summary>
    private const string Actor = "dashboard";

    public static WebApplication MapToolApprovalEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/api/db-approvals");

        group.MapGet("/", async (
            IToolApprovalStore approvals,
            IDatabaseConnectionStore connections,
            CancellationToken ct) =>
        {
            var requests = approvals.Pending();

            // The active list is the registry's connections crossed with the
            // store's live grants. A grant left behind by a deleted connection
            // has nothing to show it on.
            var grants = new List<ToolApprovalGrant>();
            foreach (var connection in await connections.ListAsync(ct))
            {
                grants.AddRange(approvals.GrantsFor(connection.Id));
            }

            return Results.Ok(new { requests, grants, settings = approvals.Settings() });
        });

        group.MapPost("/{id}/approve", async (
            string id,
            ApproveRequest? body,
            IToolApprovalStore approvals,
            IDatabaseConnectionStore connections,
            IAuditLogger audit,
            CancellationToken ct) =>
        {
            var request = approvals.Find(id);
            if (request is null) return RequestNotFound(id);

            ToolApprovalGrant? grant = null;
            if (body?.AutoAllow is { } autoAllow)
            {
                var connection = await connections.FindAsync(request.ConnectionId, ct);
                if (connection is null)
                {
                    return Refuse($"Connection '{request.ConnectionId}' no longer exists; nothing was approved.");
                }

                var refusal = GrantRefusal(connection, autoAllow.Operations, autoAllow.Minutes, out var operations);
                if (refusal is not null) return Refuse(refusal);

                // Built here but saved only after the decision: a lost
                // approve/expire race must leave no grant behind.
                var now = DateTimeOffset.UtcNow;
                grant = new ToolApprovalGrant(connection.Id, operations, now.AddMinutes(autoAllow.Minutes), now);
            }

            if (!approvals.Decide(id, approve: true, approval: "manual")) return DecisionLost(id);

            // Decide also expires a stale request and reports that as a
            // change: a grant must only follow an approval that actually
            // won, never a request that just died in the race.
            if (approvals.Find(id)?.Status != ToolApprovalStatus.Approved) return DecisionLost(id);

            if (grant is not null) approvals.SaveGrant(grant);

            await RecordAsync(audit, ApproveAction, id, request.Operation, ct);
            return Results.Ok(approvals.Find(id));
        });

        group.MapPost("/{id}/deny", async (
            string id,
            IToolApprovalStore approvals,
            IAuditLogger audit,
            CancellationToken ct) =>
        {
            var request = approvals.Find(id);
            if (request is null) return RequestNotFound(id);
            if (!approvals.Decide(id, approve: false, approval: null)) return DecisionLost(id);

            await RecordAsync(audit, DenyAction, id, request.Operation, ct);
            return Results.Ok(approvals.Find(id));
        });

        group.MapPut("/grants/{connectionId}", async (
            string connectionId,
            AutoAllowRequest body,
            IDatabaseConnectionStore connections,
            IToolApprovalStore approvals,
            IAuditLogger audit,
            CancellationToken ct) =>
        {
            var connection = await connections.FindAsync(connectionId, ct);
            if (connection is null) return ConnectionNotFound(connectionId);

            var refusal = GrantRefusal(connection, body.Operations, body.Minutes, out var operations);
            if (refusal is not null) return Refuse(refusal);

            var now = DateTimeOffset.UtcNow;
            var grant = new ToolApprovalGrant(connection.Id, operations, now.AddMinutes(body.Minutes), now);
            var stored = approvals.SaveGrant(grant);

            await RecordAsync(audit, GrantAction, connection.Id, string.Join(", ", operations), ct);
            return Results.Ok(stored);
        });

        // Without createdAt every grant of the connection goes (a connection
        // changed); with it only the grant created at that instant goes.
        group.MapDelete("/grants/{connectionId}", async (
            string connectionId,
            DateTimeOffset? createdAt,
            IToolApprovalStore approvals,
            IAuditLogger audit,
            CancellationToken ct) =>
        {
            var revoked = createdAt is { } stamp
                ? approvals.RevokeGrant(connectionId, stamp)
                : approvals.RevokeGrant(connectionId);
            if (!revoked)
            {
                return Results.NotFound(new { error = $"Connection '{connectionId}' has no auto-allow grant to revoke." });
            }

            await RecordAsync(audit, RevokeAction, connectionId, operation: null, ct);
            return Results.NoContent();
        });

        group.MapGet("/settings", (IToolApprovalStore approvals) => Results.Ok(approvals.Settings()));

        group.MapPut("/settings", (WaitSecondsRequest body, IToolApprovalStore approvals) =>
        {
            if (!ToolApprovalSettings.TryCreate(body.WaitSeconds, out var settings, out var refusal))
            {
                return Refuse(refusal ?? "waitSeconds is out of range.");
            }

            approvals.SaveSettings(settings);
            return Results.Ok(settings);
        });

        return app;
    }

    /// <summary>
    /// Why this connection may not carry a grant for these operations, or null
    /// when it may. On success <paramref name="operations"/> is the cleaned,
    /// de-duplicated list in request order.
    /// </summary>
    internal static string? GrantRefusal(
        DatabaseConnection connection,
        IReadOnlyList<string>? requested,
        int minutes,
        out IReadOnlyList<string> operations)
    {
        operations = [];

        if (minutes < 1) return "minutes must be at least 1.";

        var named = (requested ?? [])
            .Where(operation => !string.IsNullOrWhiteSpace(operation))
            .Select(operation => operation.Trim())
            .Distinct(StringComparer.Ordinal)
            .ToList();
        if (named.Count == 0) return "operations must name at least one operation.";

        if (connection.Environment == DatabaseEnvironment.Production)
        {
            return $"Connection '{connection.Name}' is a production connection; auto-allow grants are refused.";
        }

        foreach (var operation in named)
        {
            if (operation == RabbitMqApprovalOperations.Consume)
            {
                return "a consume is never auto-allowed; approve it once when it asks.";
            }
            if (operation == DatabaseWriteService.DeleteOperation)
            {
                return "a delete is never auto-allowed; approve it once when it asks.";
            }
            if (connection.ReadOnly
                && operation is DatabaseWriteService.InsertOperation
                    or DatabaseWriteService.UpdateOperation
                    or DatabaseWriteService.DdlOperation
                    or RabbitMqApprovalOperations.Publish
                    or MongoApprovalOperations.Insert
                    or MongoApprovalOperations.Update
                    or MongoApprovalOperations.Delete)

            {
                return $"connection '{connection.Name}' is read-only; no grant can allow writes on it.";
            }

            bool? permitted = operation switch
            {
                RedisApprovalOperations.Set => connection.AllowRedisSet,
                RedisApprovalOperations.Expire => connection.AllowRedisExpire,
                RedisApprovalOperations.Delete => connection.AllowRedisDelete,
                RabbitMqApprovalOperations.Publish => connection.AllowRabbitMqPublish,
                MongoApprovalOperations.Insert => connection.AllowAgentInsert,
                MongoApprovalOperations.Update => connection.AllowAgentUpdate,
                MongoApprovalOperations.Delete => connection.AllowAgentDelete,

                DatabaseWriteService.InsertOperation => connection.AllowAgentInsert,
                DatabaseWriteService.UpdateOperation => connection.AllowAgentUpdate,
                DatabaseWriteService.DdlOperation => connection.AllowAgentDdl,
                _ => null,
            };

            if (permitted is null) return $"No mutation permission exists for '{operation}' yet.";
            if (!permitted.Value)
            {
                return $"Connection '{connection.Name}' does not allow '{operation}'; enable that operation on the connection first.";
            }
        }

        operations = named;
        return null;
    }

    /// <summary>One audit entry per recorded decision, carrying the operation.</summary>
    private static ValueTask RecordAsync(
        IAuditLogger audit,
        string action,
        string target,
        string? operation,
        CancellationToken ct)
        => audit.RecordAsync(
            new AuditEvent
            {
                Trail = AuditTrail.Change,
                Category = AuditCategory.Database,
                Action = action,
                Actor = Actor,
                Target = target,
                Outcome = AuditOutcome.Success,
                Verb = operation,
            },
            ct);

    private static IResult Refuse(string reason) => Results.BadRequest(reason);

    private static IResult RequestNotFound(string id)
        => Results.NotFound(new { error = $"Approval request '{id}' does not exist; it may have finished and been removed." });

    private static IResult ConnectionNotFound(string id)
        => Results.NotFound(new { error = $"Connection '{id}' does not exist; refresh the connection list and retry." });

    private static IResult DecisionLost(string id)
        => Results.Conflict(new
        {
            error = $"Approval request '{id}' is no longer waiting for a decision - it may have expired, or someone else decided it.",
        });

    /// <summary>Body of approve: an optional auto-allow window to open with the approval.</summary>
    public sealed record ApproveRequest(AutoAllowRequest? AutoAllow);

    /// <summary>An auto-allow window: how long it stays open and which operations it covers.</summary>
    public sealed record AutoAllowRequest(
        int Minutes,
        IReadOnlyList<string>? Operations);

    /// <summary>Body of the settings route: the machine-wide wait limit in seconds.</summary>
    public sealed record WaitSecondsRequest(int WaitSeconds);
}
