namespace Eling.Core.Database;

/// <summary>An exchange in a virtual host. The default exchange has an empty name.</summary>
public sealed record RabbitMqExchangeInfo(
    string Vhost,
    string Name,
    string Type,
    bool Durable,
    bool AutoDelete,
    bool Internal);
