using System.ComponentModel;

using Eling.Backend.Identity;
using Eling.Core.Database.Writes;
using ModelContextProtocol.Server;

namespace Eling.Backend.Mcp.Tools;

/// <summary>
/// The <c>db_delete</c> write: one DELETE with a WHERE clause. A delete is
/// never covered by a grant - every call is approved by a person.
/// </summary>
[McpServerToolType]
public sealed class DatabaseDeleteTool(DatabaseWriteService writes, IAgentIdentity identity)
{
    [McpServerTool(Name = "db_delete"), Description("Delete rows with one DELETE statement on a registered SQL connection (SQLite, MySQL, PostgreSQL). Every call needs its own dashboard approval: a delete is never auto-allowed by a grant. The connection must permit agent delete and must not be read-only. A WHERE clause is required, and the statement is refused when a foreign key with ON DELETE CASCADE, SET NULL or SET DEFAULT points at the table. No comments, no WITH, no RETURNING, one statement, one target table. Over maxAffectedRows the transaction is rolled back. Reports status, affectedRows, approval and message.")]
    public async Task<DatabaseWriteResult> DeleteAsync(
        [Description("Connection id.")] string connectionId,
        [Description("One DELETE statement with a WHERE clause.")] string sql,
        [Description("Why this change is needed; shown to the approver.")] string reason,
        [Description("Database to target on a server-level connection.")] string? database = null,
        [Description("Row limit, 1-1000; over it the transaction is rolled back.")] int maxAffectedRows = 100,
        CancellationToken cancellationToken = default) =>
        await writes.ExecuteAsync(
            SqlWriteVerb.Delete, connectionId, sql, reason, database, maxAffectedRows,
            await identity.ResolveAsync(cancellationToken), cancellationToken);
}
