using System.ComponentModel;

using Eling.Core.Database.Writes;
using ModelContextProtocol.Server;

namespace Eling.Backend.Mcp.Tools;

/// <summary>
/// The <c>db_ddl</c> write: one DDL statement, approved by a person or (when
/// it cannot destroy data) a grant, executed in a transaction.
/// </summary>
[McpServerToolType]
public sealed class DatabaseDdlTool(DatabaseWriteService writes)
{
    [McpServerTool(Name = "db_ddl"), Description("Run ONE DDL statement on a registered SQL connection (SQLite, MySQL, PostgreSQL): CREATE/ALTER/DROP TABLE or VIEW, CREATE/DROP INDEX. Needs dashboard approval; a db.ddl grant can cover non-destructive statements, but a DROP always asks a person. The connection must not be read-only and must permit agent create/alter; anything that drops (DROP, ALTER ... DROP, or CREATE OR REPLACE TABLE or INDEX) needs the separate agent drop permission. No comments, no multiple statements, one object only - run a migration as one call per statement. Returns status (executed, refused, denied, expired, failed, unknown), affectedRows, approval and message. MySQL DDL commits implicitly, so a failed statement there may leave partial changes; PostgreSQL and SQLite roll it back.")]
    public Task<DatabaseWriteResult> DdlAsync(
        [Description("Connection id.")] string connectionId,
        [Description("One DDL statement.")] string sql,
        [Description("Why this change is needed; shown to the approver.")] string reason,
        [Description("Database to target on a server-level connection.")] string? database = null,
        CancellationToken cancellationToken = default) =>
        writes.ExecuteDdlAsync(connectionId, sql, reason, database, cancellationToken);
}
