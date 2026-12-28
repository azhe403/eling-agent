namespace Eling.Core.Database;

/// <summary>Queue counters and flags as the management API reports them.</summary>
public sealed record RabbitMqQueueInfo(
    string Vhost,
    string Name,
    string? Type,
    string? State,
    bool Durable,
    bool AutoDelete,
    long Messages,
    long MessagesReady,
    long MessagesUnacknowledged,
    int Consumers);
