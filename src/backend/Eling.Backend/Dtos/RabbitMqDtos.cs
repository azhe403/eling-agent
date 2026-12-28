namespace Eling.Backend.Dtos;

/// <summary>Body of the dashboard peek. Peek always requeues, so there is no removal flag.</summary>
public sealed record RabbitMqPeekRequest(
    string Vhost,
    string Queue,
    int Count = 10,
    int MaxPayloadBytes = 4096);

/// <summary>Body of the dashboard publish: exactly one of Queue or Exchange is set.</summary>
public sealed record RabbitMqPublishRequest(
    string Vhost,
    string? Queue,
    string? Exchange,
    string? RoutingKey,
    string Payload);
