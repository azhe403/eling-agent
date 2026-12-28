namespace Eling.Core.Database;

/// <summary>
/// One message read by a peek. The payload is cut at the caller's byte cap; the
/// message was requeued by the broker, never kept by Eling.
/// </summary>
public sealed record RabbitMqPeekedMessage(
    string Exchange,
    string RoutingKey,
    bool Redelivered,
    string PayloadEncoding,
    int PayloadBytes,
    bool PayloadTruncated,
    string Payload);
