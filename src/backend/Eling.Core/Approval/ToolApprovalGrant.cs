namespace Eling.Core.Approval;

/// <summary>
/// A temporary auto-allow window on one connection: a set of operation names
/// (for example <c>redis.set</c>) that run without asking until
/// <see cref="ExpiresAt"/>. One grant per connection; a newer one replaces it.
/// </summary>
public sealed record ToolApprovalGrant(
    string ConnectionId,
    IReadOnlyList<string> Operations,
    DateTimeOffset ExpiresAt,
    DateTimeOffset CreatedAt)
{
    /// <summary>
    /// Whether the grant covers <paramref name="operation"/> at
    /// <paramref name="now"/>: the operation must be named exactly, and an
    /// expired grant covers nothing.
    /// </summary>
    public bool Covers(string operation, DateTimeOffset now) =>
        !string.IsNullOrEmpty(operation)
        && now < ExpiresAt
        && Operations is not null
        && Operations.Contains(operation, StringComparer.Ordinal);
}
