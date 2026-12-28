namespace Eling.Core.Database;

/// <summary>
/// What a person is asked before one RabbitMQ write runs: the operation, the
/// connection, the vhost, the target queue or exchange, the consume count or a
/// capped publish preview, and the reason. Nothing here is written to the audit.
/// </summary>
public sealed record RabbitMqApprovalRequest(
    string Operation,
    string ConnectionId,
    string ConnectionName,
    DatabaseEnvironment Environment,
    string Vhost,
    string Target,
    string? ValuePreview,
    int? Count,
    string Reason);

/// <summary>The gate's answer; <see cref="Expired"/> means nobody answered in time.</summary>
public sealed record RabbitMqApprovalOutcome(
    bool Approved,
    bool Auto,
    bool Expired);
