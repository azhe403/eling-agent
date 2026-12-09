namespace Eling.Core.Approval;

/// <summary>
/// Puts one agent tool call in front of the shared approval queue and waits
/// for the answer: a standing grant, a person's decision, or nobody answering
/// in time.
///
/// <para>
/// The gate owns the waiting - filing the request, keeping it alive and
/// turning the queue's state into an outcome. It owns no policy of its own:
/// what a grant covers, when a heartbeat is stale and how long a request may
/// wait are the store's rules.
/// </para>
/// </summary>
public interface IToolApprovalGate
{
    /// <summary>
    /// Asks for <paramref name="request"/> and waits for the decision. A
    /// grant on its connection covering its operation approves at once
    /// without filing anything. Cancellation expires the request and
    /// rethrows.
    /// </summary>
    Task<ToolApprovalOutcome> RequestAsync(ToolApprovalRequest request, CancellationToken ct);
}
