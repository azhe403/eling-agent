namespace Eling.Backend.Apiker;

/// <summary>
/// One agent request that waits for a person's decision. The URL and body are
/// what would be sent; headers are never stored here, since they carry secrets.
/// </summary>
public sealed record ApikerApproval(
    string Id,
    string ModuleId,
    string Method,
    string Url,
    string? Body,
    string RequestName,
    string Reason,
    string Status,
    DateTimeOffset CreatedAt,
    DateTimeOffset HeartbeatAt,
    DateTimeOffset? DecidedAt);
