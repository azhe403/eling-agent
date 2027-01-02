using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Eling.Core.Approval;
using Eling.Core.Audit;
using Eling.Core.Database;
using Eling.Core.Database.Mongo;

namespace Eling.Backend.Mcp;

/// <summary>
/// What every mongo_* tool does around its call: find the connection, refuse
/// another provider or a write the connection does not permit, audit the
/// outcome, and answer a failure with its caller-safe message. The service has
/// already logged the cause.
/// </summary>
internal static class MongoToolRunner
{
    /// <summary>
    /// The longest call that can be asked about. A longer one is refused, not cut:
    /// an approver must see everything that will run.
    /// </summary>
    private const int MaxStatementCharacters = 32_000;

    public static Task<T> RunAsync<T>(
        IDatabaseConnectionStore store,
        IAuditLogger audit,
        string action,
        string connectionId,
        string? target,
        Func<DatabaseConnection, Task<T>> read,
        Func<T, int?> resultCount,
        CancellationToken ct) =>
        ExecuteAsync(store, audit, AuditTrail.Access, action, connectionId, target, read, resultCount, ct);

    /// <summary>
    /// A write: checks the connection, runs <paramref name="preflight"/> so nobody
    /// is asked about a call that cannot run, asks for approval, and checks the
    /// connection again before writing, since it may have changed meanwhile.
    /// </summary>
    public static Task<T> WriteAsync<T>(
        IDatabaseConnectionStore store,
        IAuditLogger audit,
        IToolApprovalGate gate,
        MongoToolWrite call,
        Func<DatabaseConnection, Task<MongoWritePreflight<T>>> preflight,
        Func<DatabaseConnection, Task<T>> write,
        Func<T, int?> resultCount,
        CancellationToken ct)
        where T : class =>
        ExecuteAsync(
            store,
            audit,
            AuditTrail.Change,
            call.Action,
            call.ConnectionId,
            Namespace(call.Database, call.Collection),
            async row =>
            {
                CheckPermitted(row, call);
                if (string.IsNullOrWhiteSpace(call.Reason))
                {
                    throw new MongoOperationException(MongoFailureKind.BadRequest, "reason is required: it is shown to the approver");
                }

                var before = await preflight(row);
                if (before.Settled is not null) return before.Settled;

                var outcome = await gate.RequestAsync(ApprovalRequest(row, call, before.Count), ct);
                if (!outcome.Approved)
                {
                    throw new MongoOperationException(MongoFailureKind.Forbidden, $"{outcome.Message} Nothing was written.".TrimStart());
                }

                var fresh = await store.FindAsync(call.ConnectionId, ct)
                    ?? throw new MongoOperationException(MongoFailureKind.Forbidden, "the connection no longer exists; nothing was written");
                CheckPermitted(fresh, call);
                return await write(fresh);
            },
            resultCount,
            // A write that ran is audited even when its caller has gone.
            CancellationToken.None);

    private static void CheckPermitted(DatabaseConnection row, MongoToolWrite call)
    {
        if (row.Provider != DatabaseProvider.MongoDb)
        {
            throw new MongoOperationException(MongoFailureKind.Forbidden, MongoRequirement.NotMongo(row, call.Action));
        }

        if (row.ReadOnly) throw new MongoOperationException(MongoFailureKind.Forbidden, MongoRequirement.ReadOnly(row));
        if (!call.Permitted(row))
        {
            throw new MongoOperationException(MongoFailureKind.Forbidden, MongoRequirement.NotPermitted(row, call.Action));
        }
    }

    private static ToolApprovalRequest ApprovalRequest(DatabaseConnection row, MongoToolWrite call, int count)
    {
        // The cards of the dashboard and the desktop show "sql" as the statement that will run.
        if (call.Statement.Length > MaxStatementCharacters)
        {
            throw new MongoOperationException(MongoFailureKind.BadRequest,
                $"the call is {call.Statement.Length} characters and an approver can be shown at most {MaxStatementCharacters}; "
                + "nothing was written. Split it into smaller calls");
        }

        var payload = new JsonObject
        {
            ["sql"] = call.Statement,
            ["database"] = call.Database,
            ["target"] = call.Collection,
            ["count"] = count,
        };
        if (call.MaxAffected is { } limit) payload["maxAffectedRows"] = limit;

        var now = DateTimeOffset.UtcNow;
        return new ToolApprovalRequest(
            Id: Ulid.NewUlid().ToString().ToLowerInvariant(),
            Kind: ToolApprovalKind.Mongo,
            Operation: call.Operation,
            ConnectionId: row.Id,
            ConnectionName: row.Name,
            Environment: row.Environment,
            Reason: call.Reason.Trim(),
            Payload: payload.ToJsonString(),
            Status: ToolApprovalStatus.Pending,
            CreatedAt: now,
            HeartbeatAt: now,
            DecidedAt: null,
            Approval: null,
            RequesterId: $"pid:{Environment.ProcessId}");
    }

    private static async Task<T> ExecuteAsync<T>(
        IDatabaseConnectionStore store,
        IAuditLogger audit,
        AuditTrail trail,
        string action,
        string connectionId,
        string? target,
        Func<DatabaseConnection, Task<T>> read,
        Func<T, int?> resultCount,
        CancellationToken ct)
    {
        var row = await store.FindAsync(connectionId, ct) ?? throw new KeyNotFoundException("connection not found");
        if (row.Provider != DatabaseProvider.MongoDb)
        {
            throw new InvalidOperationException(MongoRequirement.NotMongo(row, action));
        }

        var sw = Stopwatch.StartNew();
        try
        {
            var result = await read(row);
            await RecordAsync(AuditOutcome.Success, resultCount(result));
            return result;
        }
        catch (MongoOperationException ex)
        {
            await RecordAsync(ex.Kind == MongoFailureKind.Forbidden ? AuditOutcome.Denied : AuditOutcome.Error, null);
            throw new InvalidOperationException(ex.Message, ex);
        }

        ValueTask RecordAsync(AuditOutcome outcome, int? count) => audit.RecordAsync(new AuditEvent
        {
            Trail = trail,
            Category = AuditCategory.Database,
            Action = action,
            Outcome = outcome,
            Target = connectionId,
            Query = target,
            ResultCount = count,
            DurationMs = (int)sw.ElapsedMilliseconds,
        }, ct);
    }

    /// <summary>The namespace an audit entry names; never the filter, which can hold personal data.</summary>
    public static string Namespace(string? database, string collection) =>
        string.IsNullOrWhiteSpace(database) ? collection : $"{database}.{collection}";

    /// <summary>A clause as text: a JSON string is taken as the text it holds, anything else as its JSON.</summary>
    public static string? Text(JsonElement? clause) => clause switch
    {
        null or { ValueKind: JsonValueKind.Null or JsonValueKind.Undefined } => null,
        { ValueKind: JsonValueKind.String } text => text.GetString(),
        { } json => json.GetRawText(),
    };
}
