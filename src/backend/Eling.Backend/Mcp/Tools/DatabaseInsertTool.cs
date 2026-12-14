using System.ComponentModel;

using Eling.Backend.Identity;
using Eling.Core.Database.Writes;
using ModelContextProtocol.Server;

namespace Eling.Backend.Mcp.Tools;

/// <summary>
/// The <c>db_insert</c> write: one INSERT, approved by a person or a grant,
/// executed in a bounded transaction. The pipeline lives in
/// <see cref="DatabaseWriteService"/>; this tool only names the verb.
/// </summary>
[McpServerToolType]
public sealed class DatabaseInsertTool(DatabaseWriteService writes, IAgentIdentity identity)
{
    [McpServerTool(Name = "db_insert"), Description("Insert rows with one INSERT statement into a registered SQL connection (SQLite, MySQL, PostgreSQL). Needs dashboard approval, or an auto-allow grant for db.insert on that connection. The connection must permit agent insert and must not be read-only. Read the schema first with db_get_schema: every provenance column (created_at, created_by, updated_at, updated_by) the table has must appear in the statement, and Eling writes their values itself. No comments, no WITH, no RETURNING, no upsert clauses, one statement only. Over maxAffectedRows the transaction is rolled back. Reports status (executed, refused, denied, expired, rolled_back, failed, unknown), affectedRows, approval and message; read the rows back with db_query.")]
    public async Task<DatabaseWriteResult> InsertAsync(
        [Description("Connection id.")] string connectionId,
        [Description("One INSERT statement.")] string sql,
        [Description("Why this change is needed; shown to the approver.")] string reason,
        [Description("Database to target on a server-level connection.")] string? database = null,
        [Description("Row limit, 1-1000; over it the transaction is rolled back.")] int maxAffectedRows = 100,
        CancellationToken cancellationToken = default) =>
        await writes.ExecuteAsync(
            SqlWriteVerb.Insert, connectionId, sql, reason, database, maxAffectedRows,
            await identity.ResolveAsync(cancellationToken), cancellationToken);
}
