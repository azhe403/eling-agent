namespace Eling.Core.Approval;

/// <summary>
/// The machine-shared approval queue: requests waiting for a person, their
/// decisions, and the auto-allow grants that can skip the wait. Every member
/// is safe to call from several Eling processes at once; the file-backed
/// implementation serialises them on one cross-process lock.
///
/// <para>
/// A request moves <c>pending</c> -> <c>approved</c> -> <c>executing</c> ->
/// <c>done</c>, or <c>pending</c> -> <c>denied</c> / <c>expired</c>.
/// </para>
/// </summary>
public interface IToolApprovalStore
{
    /// <summary>
    /// Files a request and returns it. An existing request with the same id is
    /// replaced - ids are minted by the requester and are unique by contract.
    /// </summary>
    ToolApprovalRequest Create(ToolApprovalRequest request);

    /// <summary>The request with <paramref name="id"/>, in any state, or null.</summary>
    ToolApprovalRequest? Find(string id);

    /// <summary>Every request still waiting for a person, oldest first.</summary>
    IReadOnlyList<ToolApprovalRequest> Pending();

    /// <summary>
    /// Refreshes a waiting request's heartbeat - the caller is still alive.
    /// Terminal requests are left untouched.
    /// </summary>
    void Heartbeat(string id);

    /// <summary>
    /// Decides a pending request; true when a decision was recorded. False
    /// when the id is unknown, the request is no longer pending, or its
    /// heartbeat is stale - a stale request is expired instead, so a dead
    /// caller's request can never be approved. <paramref name="approval"/> is
    /// stored on approval only.
    /// </summary>
    bool Decide(string id, bool approve, string? approval);

    /// <summary>
    /// Moves an approved request to executing: true exactly once. Only the
    /// process that created the request is meant to claim it; when the request
    /// records a requester, a different one is refused.
    /// </summary>
    bool Claim(string id, string? requesterId = null);

    /// <summary>Marks an executing request done; any other state is a no-op.</summary>
    void Complete(string id);

    /// <summary>
    /// Expires a waiting request (pending or approved, never executing).
    /// Terminal requests are left untouched.
    /// </summary>
    void Expire(string id);

    /// <summary>The unexpired grants of a connection, oldest first; empty when none.</summary>
    IReadOnlyList<ToolApprovalGrant> GrantsFor(string connectionId);

    /// <summary>
    /// Adds a grant as its own row; it replaces one of the same connection only when both name the same operations.
    /// Returns the stored grant, whose CreatedAt is a tick later when another row of the connection holds that instant.
    /// </summary>
    ToolApprovalGrant SaveGrant(ToolApprovalGrant grant);

    /// <summary>Removes every grant of the connection: true when one was removed.</summary>
    bool RevokeGrant(string connectionId);

    /// <summary>Removes only the grant created at <paramref name="createdAt"/>: true when one was removed.</summary>
    bool RevokeGrant(string connectionId, DateTimeOffset createdAt);

    /// <summary>The machine-wide wait limit; the default when none was chosen.</summary>
    ToolApprovalSettings Settings();

    /// <summary>Saves the machine-wide wait limit.</summary>
    void SaveSettings(ToolApprovalSettings settings);

    /// <summary>Removes finished requests older than 24 hours.</summary>
    void Cleanup(DateTimeOffset now);
}
