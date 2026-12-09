namespace Eling.Core.Database;

/// <summary>
/// What one Redis mutation attempt came to, in the vocabulary the MCP tools
/// return and the audit entry records.
///
/// <para>
/// The status separates three things a caller must not confuse: a refusal
/// (nothing ran and nothing will), a decision (a person said no, or nobody
/// answered), and a failure of the server itself.
/// <see cref="RedisMutationStatus.Unknown"/> is the one that must never be
/// retried blindly: the command may have run and only its reply was lost, so
/// its message points at a re-read instead.
/// </para>
/// </summary>
public sealed record RedisMutationResult(
    RedisMutationStatus Status,
    bool Applied,
    string? Approval,
    string Message)
{
    public static RedisMutationResult Executed(bool applied, string? approval, string message) =>
        new(RedisMutationStatus.Executed, applied, approval, message);

    public static RedisMutationResult Refused(string message) =>
        new(RedisMutationStatus.Refused, false, null, message);

    public static RedisMutationResult Denied(string message) =>
        new(RedisMutationStatus.Denied, false, null, message);

    public static RedisMutationResult Expired(string message) =>
        new(RedisMutationStatus.Expired, false, null, message);

    public static RedisMutationResult Failed(string message) =>
        new(RedisMutationStatus.Failed, false, null, message);

    public static RedisMutationResult Unknown(string message) =>
        new(RedisMutationStatus.Unknown, false, null, message);
}

/// <summary>
/// The outcome of one mutation attempt. <c>Executed</c> carries whether the
/// command changed anything; <c>Unknown</c> means it may have run.
/// </summary>
public enum RedisMutationStatus
{
    Executed,
    Refused,
    Denied,
    Expired,
    Failed,
    Unknown
}
