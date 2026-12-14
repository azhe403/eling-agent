using Eling.Core.Database;

namespace Eling.Core.Approval;

/// <summary>
/// One agent tool call waiting for a person: what would run, on which
/// connection, and why - plus the capped preview the requester supplied.
///
/// <para>
/// The payload is the requester's own text (the statement, the key or the
/// value preview), capped at 1 KB. No credentials go in here: the file is
/// shared by every process on the machine.
/// </para>
/// </summary>
public sealed record ToolApprovalRequest(
    string Id,
    string Kind,
    string Operation,
    string ConnectionId,
    string ConnectionName,
    DatabaseEnvironment Environment,
    string Reason,
    string Payload,
    string Status,
    DateTimeOffset CreatedAt,
    DateTimeOffset HeartbeatAt,
    DateTimeOffset? DecidedAt,
    string? Approval,
    // Who filed the request, so only that process can claim it. Optional so a
    // queue written before the field existed still deserializes and is usable.
    string? RequesterId = null,
    // False for an operation that may never be covered by a standing grant
    // (a delete): the gate asks a person even when a grant names it.
    bool AllowAuto = true);
