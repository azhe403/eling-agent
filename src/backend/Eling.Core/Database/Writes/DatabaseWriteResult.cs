namespace Eling.Core.Database.Writes;

/// <summary>
/// What one write tool call came to, in the vocabulary the MCP tools return.
/// <c>executed</c> and <c>rolled_back</c> carry the affected count;
/// <c>unknown</c> means the commit may or may not have happened and must not
/// be retried blindly.
/// </summary>
public sealed record DatabaseWriteResult(
    string Status,
    int? AffectedRows,
    string? Approval,
    string Message)
{
    public const string Executed = "executed";
    public const string Refused = "refused";
    public const string Denied = "denied";
    public const string Expired = "expired";
    public const string RolledBack = "rolled_back";
    public const string Failed = "failed";
    public const string Unknown = "unknown";

    public static DatabaseWriteResult Of(string status, string message, int? affectedRows = null, string? approval = null) =>
        new(status, affectedRows, approval, message);
}
