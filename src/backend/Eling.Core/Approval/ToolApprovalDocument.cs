namespace Eling.Core.Approval;

/// <summary>
/// The on-disk shape of the shared approval file: the requests in every
/// state, the auto-allow grants and the machine-wide wait limit.
///
/// <para>
/// Storage, not a contract: the dashboard reads the queue through the REST
/// routes, and every section is written by <see cref="ToolApprovalStore"/>
/// under its lock. A hand-edited file that is missing a section reads as an
/// empty one rather than failing.
/// </para>
/// </summary>
public sealed class ToolApprovalDocument
{
    /// <summary>Every request still in the file, in any state.</summary>
    public List<ToolApprovalRequest> Requests { get; set; } = [];

    /// <summary>Auto-allow grants: a connection may hold several, each with its own operations and expiry.</summary>
    public List<ToolApprovalGrant> Grants { get; set; } = [];

    /// <summary>The machine-wide wait limit.</summary>
    public ToolApprovalSettings Settings { get; set; } = new(ToolApprovalSettings.Default);
}
