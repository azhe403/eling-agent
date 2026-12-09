namespace Eling.Core.Database;

/// <summary>
/// What a person is asked to approve before one Redis mutation runs: the
/// operation, the connection and database it lands on, the key, and enough of
/// the change to judge it - a capped value preview for a set, the TTL or the
/// persist flag for an expire.
///
/// <para>
/// The value preview is the only place a value leaves the mutation, and it is
/// capped: the approval card has to show what will be written, but the
/// request is not a way to read a 64 KB value back. Nothing here is ever
/// written to the audit trail.
/// </para>
/// </summary>
public sealed record RedisApprovalRequest(
    string Operation,
    string ConnectionId,
    string ConnectionName,
    DatabaseEnvironment Environment,
    RedisDatabaseIndex Database,
    string Key,
    string? ValuePreview,
    int? TtlSeconds,
    bool Persist,
    string Reason);

/// <summary>
/// The gate's answer: approved, and if so whether a standing auto-allow
/// window covered it rather than a person clicking once.
/// <see cref="Expired"/> is the "nobody answered in time" case, distinct from
/// a denial.
/// </summary>
public sealed record RedisApprovalOutcome(
    bool Approved,
    bool Auto,
    bool Expired);
