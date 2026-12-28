namespace Eling.Core.Database;

/// <summary>A RabbitMQ virtual host, named as the broker reports it.</summary>
public sealed record RabbitMqVhostInfo(string Name);
