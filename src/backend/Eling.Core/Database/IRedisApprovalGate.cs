namespace Eling.Core.Database;

/// <summary>
/// Asks a person - or a standing auto-allow window - to approve one Redis
/// mutation, and waits for the answer.
///
/// <para>
/// The mutation service owns what to do with the answer; the gate owns only
/// how the question reaches the shared approval store. That split is what
/// lets the pipeline be tested without the store, and lets the store's
/// implementation change without touching the pipeline.
/// </para>
/// </summary>
public interface IRedisApprovalGate
{
    Task<RedisApprovalOutcome> RequestAsync(
        RedisApprovalRequest request,
        CancellationToken ct = default);
}
