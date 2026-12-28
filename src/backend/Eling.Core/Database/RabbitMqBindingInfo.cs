namespace Eling.Core.Database;

/// <summary>A binding from an exchange to a queue or another exchange.</summary>
public sealed record RabbitMqBindingInfo(
    string Source,
    string DestinationType,
    string Destination,
    string RoutingKey);
