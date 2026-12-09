namespace Eling.Core.Approval;

/// <summary>
/// The states a tool-approval request moves through: <c>pending</c> waits for
/// a person; <c>approved</c> and <c>executing</c> belong to the requester that
/// filed it; <c>done</c>, <c>denied</c> and <c>expired</c> are terminal.
///
/// <para>
/// Strings rather than an enum: the value is written to the shared JSON file
/// and read by the dashboard verbatim, so the spelling is the contract.
/// </para>
/// </summary>
public static class ToolApprovalStatus
{
    public const string Pending = "pending";

    public const string Approved = "approved";

    public const string Executing = "executing";

    public const string Done = "done";

    public const string Denied = "denied";

    public const string Expired = "expired";
}
