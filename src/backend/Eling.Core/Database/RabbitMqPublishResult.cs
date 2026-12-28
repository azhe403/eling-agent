namespace Eling.Core.Database;

/// <summary>
/// The broker's answer to a publish. <see cref="Routed"/> is false when no queue
/// matched, so the message was dropped silently by the broker.
/// </summary>
public sealed record RabbitMqPublishResult(
    string Vhost,
    string TargetKind,
    string Target,
    bool Routed);
