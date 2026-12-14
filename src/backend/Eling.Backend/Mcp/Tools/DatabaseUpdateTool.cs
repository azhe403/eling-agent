using System.ComponentModel;

using Eling.Backend.Identity;
using Eling.Core.Database.Writes;
using ModelContextProtocol.Server;

namespace Eling.Backend.Mcp.Tools;

/// <summary>
/// The <c>db_update</c> write: one UPDATE with a WHERE clause, approved by a
/// person or a grant, executed in a bounded transaction.
/// </summary>
[McpServerToolType]
public sealed class DatabaseUpdateTool(DatabaseWriteService writes, IAgentIdentity identity)
{
    [McpServerTool(Name = "db_update"), Description("Update rows with one UPDATE statement on a registered SQL connection (SQLite, MySQL, PostgreSQL). Needs dashboard approval, or an auto-allow grant for db.update on that connection. The connection must permit agent update and must not be read-only. Read the schema first with db_get_schema: the statement must assign updated_at/updated_by when the table has them (Eling writes the values), must not assign created_at/created_by, and a WHERE clause is required. No comments, no WITH, no RETURNING, one statement, one target table. Over maxAffectedRows the transaction is rolled back. Reports status, affectedRows, approval and message.")]
    public async Task<DatabaseWriteResult> UpdateAsync(
        [Description("Connection id.")] string connectionId,
        [Description("One UPDATE statement with a WHERE clause.")] string sql,
        [Description("Why this change is needed; shown to the approver.")] string reason,
        [Description("Database to target on a server-level connection.")] string? database = null,
        [Description("Row limit, 1-1000; over it the transaction is rolled back.")] int maxAffectedRows = 100,
        CancellationToken cancellationToken = default) =>
        await writes.ExecuteAsync(
            SqlWriteVerb.Update, connectionId, sql, reason, database, maxAffectedRows,
            await identity.ResolveAsync(cancellationToken), cancellationToken);
}
