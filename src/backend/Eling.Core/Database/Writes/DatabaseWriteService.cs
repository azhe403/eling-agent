using System.Text.Json.Nodes;

using Eling.Core.Approval;
using Eling.Core.Audit;
using Eling.Core.Database.Adapters;

namespace Eling.Core.Database.Writes;

/// <summary>
/// The one pipeline behind db_insert, db_update and db_delete: eligibility,
/// the strict statement guard, target checks, provenance stamping, a person's
/// approval (or a standing grant), then a bounded transactional execute.
///
/// <para>
/// Every check runs twice - before the request is filed, and again right
/// before execution - because the connection row may change while a person
/// is deciding. Nothing is executed unless both passes agree.
/// </para>
/// </summary>
public sealed class DatabaseWriteService(
    IDatabaseConnectionStore store,
    IDatabaseReadService readService,
    IToolApprovalGate gate,
    IAuditLogger audit,
    TimeProvider time)
{
    public const int MinAffectedRows = 1;
    public const int MaxAffectedRows = 1000;

    public const string InsertOperation = "db.insert";
    public const string UpdateOperation = "db.update";
    public const string DeleteOperation = "db.delete";
    public const string DdlOperation = "db.ddl";

    /// <summary>The grant operation name for a verb: db.insert, db.update, db.delete.</summary>
    public static string OperationName(SqlWriteVerb verb) => verb switch
    {
        SqlWriteVerb.Insert => InsertOperation,
        SqlWriteVerb.Update => UpdateOperation,
        _ => DeleteOperation
    };

    public async Task<DatabaseWriteResult> ExecuteAsync(
        SqlWriteVerb verb,
        string connectionId,
        string sql,
        string reason,
        string? database,
        int maxAffectedRows,
        string identity,
        CancellationToken ct = default)
    {
        if (maxAffectedRows is < MinAffectedRows or > MaxAffectedRows)
        {
            return Refused($"maxAffectedRows must be between {MinAffectedRows} and {MaxAffectedRows}");
        }
        if (string.IsNullOrWhiteSpace(reason))
        {
            return Refused("reason is required: it is shown to the approver");
        }

        var row = await store.FindAsync(connectionId, ct);
        if (row is null) return Refused($"connection '{connectionId}' not found");

        var refusal = Eligibility(row, verb);
        if (refusal is not null) return Refused(refusal);

        var prepared = await PrepareAsync(row, verb, sql, database, identity, ct);
        if (prepared.Refusal is not null) return Refused(prepared.Refusal);
        var table = prepared.Table!;
        var stamped = prepared.Sql!;

        var operation = OperationName(verb);
        var now = time.GetUtcNow();
        var request = new ToolApprovalRequest(
            Id: Ulid.NewUlid().ToString().ToLowerInvariant(),
            Kind: ToolApprovalKind.Sql,
            Operation: operation,
            ConnectionId: row.Id,
            ConnectionName: row.Name,
            Environment: row.Environment,
            Reason: reason.Trim(),
            Payload: Payload(verb, stamped, database, maxAffectedRows, identity),
            Status: ToolApprovalStatus.Pending,
            CreatedAt: now,
            HeartbeatAt: now,
            DecidedAt: null,
            Approval: null,
            RequesterId: $"pid:{Environment.ProcessId}",
            // A delete is never covered by a standing grant.
            AllowAuto: verb != SqlWriteVerb.Delete);

        ToolApprovalOutcome outcome;
        try
        {
            outcome = await gate.RequestAsync(request, ct);
        }
        catch (OperationCanceledException)
        {
            await RecordAsync(verb, row, table.Name, AuditOutcome.Error, "cancelled", ct: CancellationToken.None);
            throw;
        }

        if (!outcome.Approved)
        {
            var status = outcome.Expired ? DatabaseWriteResult.Expired : DatabaseWriteResult.Denied;
            await RecordAsync(verb, row, table.Name, AuditOutcome.Denied, outcome.Expired ? "expired" : "denied", ct: CancellationToken.None);
            return new DatabaseWriteResult(status, null, null, outcome.Message ?? status);
        }
        var approval = outcome.Auto ? "auto" : "manual";

        // The row may have changed while a person was deciding.
        var fresh = await store.FindAsync(connectionId, ct);
        if (fresh is null) return Refused($"connection '{connectionId}' no longer exists");
        refusal = Eligibility(fresh, verb);
        if (refusal is null)
        {
            var recheck = await PrepareAsync(fresh, verb, sql, database, identity, ct);
            refusal = recheck.Refusal;
            if (refusal is null) stamped = recheck.Sql!;
        }
        if (refusal is not null)
        {
            await RecordAsync(verb, fresh, table.Name, AuditOutcome.Denied, "recheck refused", CancellationToken.None);
            return Refused(refusal);
        }

        BoundedExecuteResult result;
        try
        {
            var adapter = DatabaseAdapterFactory.CreateAdapter(DatabaseConnectionStringFactory.Target(fresh, database));
            result = await adapter.ExecuteBoundedAsync(stamped, maxAffectedRows, ct);
        }
        catch (DatabaseCommitUnknownException)
        {
            await RecordAsync(verb, fresh, table.Name, AuditOutcome.Error, "commit outcome unknown", CancellationToken.None);
            return new DatabaseWriteResult(
                DatabaseWriteResult.Unknown, null, approval,
                "the commit may or may not have been applied; verify the data before retrying");
        }
        catch (Exception ex)
        {
            await RecordAsync(verb, fresh, table.Name, AuditOutcome.Error, ex.Message, CancellationToken.None);
            return new DatabaseWriteResult(DatabaseWriteResult.Failed, null, approval, $"nothing was committed: {ex.Message}");
        }

        if (!result.Committed)
        {
            await RecordAsync(verb, fresh, table.Name, AuditOutcome.Denied, $"rolled back at {result.AffectedRows} rows", CancellationToken.None);
            return new DatabaseWriteResult(
                DatabaseWriteResult.RolledBack, result.AffectedRows, approval,
                $"{result.AffectedRows} rows would change, over the {maxAffectedRows}-row limit; the transaction was rolled back");
        }

        await RecordAsync(verb, fresh, table.Name, AuditOutcome.Success, approval, CancellationToken.None, result.AffectedRows);
        return new DatabaseWriteResult(
            DatabaseWriteResult.Executed, result.AffectedRows, approval,
            $"{result.AffectedRows} rows changed ({approval} approval)");
    }

    /// <summary>
    /// Runs one DDL statement: the same approval queue and audit as a write,
    /// but no provenance and no row limit - DDL reports no meaningful affected
    /// count. A DROP is never covered by a grant.
    /// </summary>
    public async Task<DatabaseWriteResult> ExecuteDdlAsync(
        string connectionId,
        string sql,
        string reason,
        string? database,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(reason))
        {
            return Refused("reason is required: it is shown to the approver");
        }

        var row = await store.FindAsync(connectionId, ct);
        if (row is null) return Refused($"connection '{connectionId}' not found");

        var refusal = DdlConnectionRefusal(row);
        if (refusal is not null) return Refused(refusal);

        SqlDdlPlan plan;
        try
        {
            plan = SqlDdlGuard.Check(sql);
        }
        catch (SqlWriteGuardException ex)
        {
            return Refused(ex.Message);
        }

        refusal = DdlPermissionRefusal(row, plan);
        if (refusal is not null) return Refused(refusal);

        var now = time.GetUtcNow();
        var request = new ToolApprovalRequest(
            Id: Ulid.NewUlid().ToString().ToLowerInvariant(),
            Kind: ToolApprovalKind.Sql,
            Operation: DdlOperation,
            ConnectionId: row.Id,
            ConnectionName: row.Name,
            Environment: row.Environment,
            Reason: reason.Trim(),
            Payload: DdlPayload(plan, database),
            Status: ToolApprovalStatus.Pending,
            CreatedAt: now,
            HeartbeatAt: now,
            DecidedAt: null,
            Approval: null,
            RequesterId: $"pid:{Environment.ProcessId}",
            // A DROP always asks a person, even when a db.ddl grant names
            // the connection.
            AllowAuto: !plan.Destructive);

        ToolApprovalOutcome outcome;
        try
        {
            outcome = await gate.RequestAsync(request, ct);
        }
        catch (OperationCanceledException)
        {
            await RecordDdlAsync(row, plan.Target, AuditOutcome.Error, "cancelled", CancellationToken.None);
            throw;
        }

        if (!outcome.Approved)
        {
            var status = outcome.Expired ? DatabaseWriteResult.Expired : DatabaseWriteResult.Denied;
            await RecordDdlAsync(row, plan.Target, AuditOutcome.Denied, outcome.Expired ? "expired" : "denied", CancellationToken.None);
            return new DatabaseWriteResult(status, null, null, outcome.Message ?? status);
        }
        var approval = outcome.Auto ? "auto" : "manual";

        var fresh = await store.FindAsync(connectionId, ct);
        if (fresh is null) return Refused($"connection '{connectionId}' no longer exists");
        refusal = DdlConnectionRefusal(fresh) ?? DdlPermissionRefusal(fresh, plan);
        if (refusal is not null)
        {
            await RecordDdlAsync(fresh, plan.Target, AuditOutcome.Denied, "recheck refused", CancellationToken.None);
            return Refused(refusal);
        }

        BoundedExecuteResult result;
        try
        {
            var adapter = DatabaseAdapterFactory.CreateAdapter(DatabaseConnectionStringFactory.Target(fresh, database));
            result = await adapter.ExecuteBoundedAsync(plan.Sql, int.MaxValue, ct);
        }
        catch (DatabaseCommitUnknownException)
        {
            await RecordDdlAsync(fresh, plan.Target, AuditOutcome.Error, "commit outcome unknown", CancellationToken.None);
            return new DatabaseWriteResult(
                DatabaseWriteResult.Unknown, null, approval,
                "the commit may or may not have been applied; check the schema before retrying");
        }
        catch (Exception ex)
        {
            await RecordDdlAsync(fresh, plan.Target, AuditOutcome.Error, ex.Message, CancellationToken.None);
            return new DatabaseWriteResult(DatabaseWriteResult.Failed, null, approval, $"nothing was committed: {ex.Message}");
        }

        await RecordDdlAsync(fresh, plan.Target, AuditOutcome.Success, approval, CancellationToken.None, result.AffectedRows);
        return new DatabaseWriteResult(
            DatabaseWriteResult.Executed, result.AffectedRows, approval,
            $"DDL executed on {plan.Target} ({approval} approval)");
    }

    private static string? DdlConnectionRefusal(DatabaseConnection row)
    {
        if (row.Provider is not (DatabaseProvider.Sqlite or DatabaseProvider.MySql or DatabaseProvider.PostgreSql))
        {
            return $"db.ddl needs a SQLite, MySQL or PostgreSQL connection; '{row.Name}' is {row.Provider}";
        }
        if (row.ReadOnly)
        {
            return "mutations are not allowed on a read-only connection";
        }
        return null;
    }

    /// <summary>
    /// CREATE and ALTER share one permission and dropping has its own. An
    /// ALTER that drops something (a column, a constraint) needs both.
    /// </summary>
    private static string? DdlPermissionRefusal(DatabaseConnection row, SqlDdlPlan plan)
    {
        if (plan.Verb != "drop" && !row.AllowAgentDdl)
        {
            return $"agent create/alter is not allowed on '{row.Name}': enable it for this connection";
        }
        return plan.Destructive && !row.AllowAgentDrop
            ? $"agent drop is not allowed on '{row.Name}': enable it for this connection"
            : null;
    }

    private static string DdlPayload(SqlDdlPlan plan, string? database)
    {
        var payload = new JsonObject
        {
            ["verb"] = "ddl",
            ["objectKind"] = plan.ObjectKind,
            ["target"] = plan.Target,
            ["destructive"] = plan.Destructive,
            ["sql"] = plan.Sql,
            ["database"] = database,
        };
        return payload.ToJsonString();
    }

    private async Task RecordDdlAsync(
        DatabaseConnection row,
        string target,
        AuditOutcome outcome,
        string detail,
        CancellationToken ct,
        int? affected = null) =>
        await audit.RecordAsync(new AuditEvent
        {
            Trail = AuditTrail.Change,
            Category = AuditCategory.Database,
            Action = DdlOperation,
            Actor = "agent",
            Target = row.Id,
            Outcome = outcome,
            Query = target,
            Verb = detail,
            ResultCount = affected,
        }, ct);

    /// <summary>Why the connection cannot carry this write, or null when it can.</summary>
    private static string? Eligibility(DatabaseConnection row, SqlWriteVerb verb)
    {
        if (row.Provider is not (DatabaseProvider.Sqlite or DatabaseProvider.MySql or DatabaseProvider.PostgreSql))
        {
            return $"{OperationName(verb)} needs a SQLite, MySQL or PostgreSQL connection; '{row.Name}' is {row.Provider}";
        }
        if (row.ReadOnly)
        {
            return "mutations are not allowed on a read-only connection";
        }
        var allowed = verb switch
        {
            SqlWriteVerb.Insert => row.AllowAgentInsert,
            SqlWriteVerb.Update => row.AllowAgentUpdate,
            _ => row.AllowAgentDelete
        };
        return allowed
            ? null
            : $"agent {verb.ToString().ToLowerInvariant()} is not allowed on '{row.Name}': enable that operation for this connection";
    }

    /// <summary>The stamped statement, or the reason it cannot be prepared.</summary>
    private sealed record Prepared(
        string? Sql,
        TableSchema? Table,
        string? Refusal);

    private async Task<Prepared> PrepareAsync(
        DatabaseConnection row,
        SqlWriteVerb verb,
        string sql,
        string? database,
        string identity,
        CancellationToken ct)
    {
        SqlWritePlan plan;
        try
        {
            plan = SqlWriteGuard.Check(verb, sql);
        }
        catch (SqlWriteGuardException ex)
        {
            return new Prepared(null, null, ex.Message);
        }

        DatabaseSchemaInfo schema;
        try
        {
            schema = await readService.GetSchemaAsync(row, database, ct, preferCache: false);
        }
        catch (Exception ex)
        {
            return new Prepared(null, null, $"the schema could not be read, so the target cannot be checked: {ex.Message}");
        }

        var table = schema.Tables.FirstOrDefault(t =>
            string.Equals(t.Name, plan.Table, StringComparison.OrdinalIgnoreCase));
        if (table is null)
        {
            return new Prepared(null, null, $"table '{plan.Table}' not found on this connection");
        }
        if (string.Equals(table.Kind, "view", StringComparison.OrdinalIgnoreCase))
        {
            return new Prepared(null, null, $"'{table.Name}' is a view; write tools only target base tables");
        }

        var targetRefusal = await TargetChecksAsync(row, table, verb, ct);
        if (targetRefusal is not null) return new Prepared(null, table, targetRefusal);

        try
        {
            var stamped = ProvenanceStamp.Apply(plan, table, identity, time.GetUtcNow(), row.Provider);
            return new Prepared(stamped.Sql, table, null);
        }
        catch (SqlWriteGuardException ex)
        {
            return new Prepared(null, table, ex.Message);
        }
    }

    /// <summary>
    /// Checks the live database rather than only the parsed statement: the
    /// target's own definition, the foreign keys that point at it, and the
    /// triggers or engines that would change more than the statement says.
    /// A check that cannot complete refuses the request.
    /// </summary>
    private async Task<string?> TargetChecksAsync(
        DatabaseConnection row,
        TableSchema table,
        SqlWriteVerb verb,
        CancellationToken ct)
    {
        try
        {
            var adapter = DatabaseAdapterFactory.CreateAdapter(row);
            var target = QuoteIdentifier(row.Provider, table.Name);

            if (verb == SqlWriteVerb.Delete)
            {
                var cascading = row.Provider switch
                {
                    DatabaseProvider.Sqlite => await SqliteCascadeAsync(adapter, table.Name, ct),
                    DatabaseProvider.MySql => await MySqlCascadeAsync(adapter, table.Name, ct),
                    _ => await PostgresCascadeAsync(adapter, table.Name, ct)
                };
                if (cascading is not null)
                {
                    return $"'{table.Name}' is referenced by {cascading}, which can change other rows; delete those rows first or drop the constraint";
                }
            }

            if (row.Provider == DatabaseProvider.MySql)
            {
                var engine = await ScalarAsync(adapter,
                    $"SELECT engine FROM information_schema.tables WHERE table_schema = DATABASE() AND table_name = {Literal(table.Name)}", ct);
                if (!string.Equals(engine, "InnoDB", StringComparison.OrdinalIgnoreCase))
                {
                    return $"'{table.Name}' uses engine '{engine ?? "unknown"}'; write tools need a transactional engine (InnoDB)";
                }

                var trigger = await ScalarAsync(adapter,
                    $"SELECT trigger_name FROM information_schema.triggers WHERE event_object_schema = DATABASE() AND event_object_table = {Literal(table.Name)} LIMIT 1", ct);
                if (trigger is not null)
                {
                    return $"'{table.Name}' has trigger '{trigger}'; a write there can change more than the statement says";
                }
            }

            if (row.Provider == DatabaseProvider.Sqlite && verb != SqlWriteVerb.Delete)
            {
                // A table defined with ON CONFLICT REPLACE turns even a plain
                // INSERT or UPDATE into a delete of the conflicting rows.
                var definition = await ScalarAsync(adapter,
                    $"SELECT sql FROM sqlite_master WHERE type = 'table' AND name = {Literal(table.Name)}", ct) ?? "";
                var normalized = definition.ToUpperInvariant();
                if (normalized.IndexOf("ON CONFLICT REPLACE", StringComparison.Ordinal) >= 0
                    || normalized.IndexOf("OR REPLACE", StringComparison.Ordinal) >= 0)
                {
                    return $"'{table.Name}' is defined with a REPLACE conflict policy; a plain write could delete rows";
                }
            }

            _ = target;
            return null;
        }
        catch (Exception ex)
        {
            return $"the target checks could not complete: {ex.Message}";
        }
    }

    private static async Task<string?> SqliteCascadeAsync(IDatabaseAdapter adapter, string table, CancellationToken ct)
    {
        var rows = await adapter.QueryAsync(
            $"PRAGMA foreign_key_list({QuoteIdentifier(DatabaseProvider.Sqlite, table)})", 100, ct);
        foreach (var r in rows.Rows)
        {
            // id, seq, table, from, to, on_update, on_delete, match
            var onDelete = r.Count > 6 ? Convert.ToString(r[6]) ?? "" : "";
            var parent = r.Count > 2 ? Convert.ToString(r[2]) ?? "" : "";
            if (onDelete.Equals("CASCADE", StringComparison.OrdinalIgnoreCase)
                || onDelete.Equals("SET NULL", StringComparison.OrdinalIgnoreCase)
                || onDelete.Equals("SET DEFAULT", StringComparison.OrdinalIgnoreCase))
            {
                return $"'{parent}' (ON DELETE {onDelete})";
            }
        }
        return null;
    }

    private static async Task<string?> MySqlCascadeAsync(IDatabaseAdapter adapter, string table, CancellationToken ct) =>
        await ScalarAsync(adapter,
            "SELECT constraint_name FROM information_schema.referential_constraints "
            + $"WHERE constraint_schema = DATABASE() AND referenced_table_name = {Literal(table)} "
            + "AND delete_rule IN ('CASCADE', 'SET NULL', 'SET DEFAULT') LIMIT 1", ct);

    private static async Task<string?> PostgresCascadeAsync(IDatabaseAdapter adapter, string table, CancellationToken ct) =>
        await ScalarAsync(adapter,
            "SELECT conname FROM pg_constraint WHERE contype = 'f' "
            + $"AND confrelid = to_regclass({Literal(QuoteIdentifier(DatabaseProvider.PostgreSql, table))}) "
            + "AND confdeltype IN ('c', 'n', 'd') LIMIT 1", ct);

    /// <summary>The first column of the first row, or null.</summary>
    private static async Task<string?> ScalarAsync(IDatabaseAdapter adapter, string sql, CancellationToken ct)
    {
        var result = await adapter.QueryAsync(sql, 1, ct);
        if (result.Rows.Count == 0 || result.Rows[0].Count == 0) return null;
        var value = result.Rows[0][0];
        return value is null or DBNull ? null : Convert.ToString(value);
    }

    private static string QuoteIdentifier(DatabaseProvider provider, string name) =>
        provider == DatabaseProvider.MySql
            ? "`" + name.Replace("`", "``") + "`"
            : "\"" + name.Replace("\"", "\"\"") + "\"";

    private static string Literal(string value) => "'" + value.Replace("'", "''") + "'";

    /// <summary>The card's payload: the statement as it will run, never a credential.</summary>
    private static string Payload(
        SqlWriteVerb verb, string sql, string? database, int maxAffectedRows, string identity)
    {
        var payload = new JsonObject
        {
            ["verb"] = verb.ToString().ToLowerInvariant(),
            ["sql"] = sql,
            ["database"] = database,
            ["maxAffectedRows"] = maxAffectedRows,
            ["identity"] = identity,
        };
        return payload.ToJsonString();
    }

    private async Task RecordAsync(
        SqlWriteVerb verb,
        DatabaseConnection row,
        string table,
        AuditOutcome outcome,
        string detail,
        CancellationToken ct,
        int? affected = null) =>
        await audit.RecordAsync(new AuditEvent
        {
            Trail = AuditTrail.Change,
            Category = AuditCategory.Database,
            Action = OperationName(verb),
            Actor = "agent",
            Target = row.Id,
            Outcome = outcome,
            Query = table,
            Verb = detail,
            ResultCount = affected,
        }, ct);

    private static DatabaseWriteResult Refused(string message) =>
        new(DatabaseWriteResult.Refused, null, null, message);
}
