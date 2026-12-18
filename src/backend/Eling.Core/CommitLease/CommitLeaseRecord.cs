namespace Eling.Core.CommitLease;

/// <summary>
/// A single lease on shared work. A lease is live while
/// <c>now - LastHeartbeat &lt; TtlSeconds</c>; at or beyond the TTL boundary it
/// is stale and drops from the active list into the recently-released list
/// with reason <c>stale</c>. <see cref="ReleasedAt"/> and
/// <see cref="ReleaseReason"/> are set only once the lease leaves the active
/// list (<c>explicit</c>, <c>stale</c>, <c>post-commit</c>, <c>forced</c>).
/// </summary>
public sealed record CommitLeaseRecord
{
    public required string LeaseId { get; init; }

    public required string CallerId { get; init; }

    public required CommitLeaseKind Kind { get; init; }

    public required string Checkout { get; init; }

    public required string? Branch { get; init; }

    public required DateTimeOffset Since { get; init; }

    public required DateTimeOffset LastHeartbeat { get; init; }

    public required int TtlSeconds { get; init; }

    public required string[]? Paths { get; init; }

    /// <summary>
    /// The lease's one-line description. The property keeps its historical name
    /// (and JSON key <c>intent</c>) because the store file is shared by every
    /// eling process on the machine; the agent-facing surface calls it
    /// <c>description</c>.
    /// </summary>
    public required string? Intent { get; init; }

    /// <summary>
    /// Process id of the claiming backend, stamped by the store at claim time.
    /// The lease store is machine-global, so a recorded id that no longer names
    /// a running process proves the holder died without releasing: the sweep
    /// drops such a lease immediately instead of waiting out the whole TTL.
    /// Null on legacy records (and on records seeded by a writer that is not a
    /// process): those keep the TTL as their only expiry, never a guess.
    /// </summary>
    public int? ProcessId { get; init; }

    /// <summary>
    /// Secret issued by the server at claim time and returned to the claimant.
    /// Required for release once set (new leases always carry one). Sibling
    /// chats can read every public surface (list_active, SSE, dashboard) but
    /// never see this token — so they cannot release a foreign lease, even
    /// though they know the owner's caller id.
    /// </summary>
    public string? LeaseToken { get; init; }

    public DateTimeOffset? ReleasedAt { get; init; }

    public string? ReleaseReason { get; init; }
}
