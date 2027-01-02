using System;

namespace Eling.Desktop.Models;

/// <summary>
/// The subset of a database connection the approvals page reads, as the shared
/// <c>/api/databases</c> endpoint answers it. A flag missing from the answer reads as off.
/// </summary>
public sealed record ApprovalConnectionDto
{
    public string? Id { get; init; }

    public string? Name { get; init; }

    public string? Provider { get; init; }

    public string? Environment { get; init; }

    /// <summary>The database refuses writes; no agent grant can apply.</summary>
    public bool ReadOnly { get; init; }

    public bool AllowAgentInsert { get; init; }

    public bool AllowAgentUpdate { get; init; }

    public bool AllowAgentDelete { get; init; }

    public bool AllowAgentDdl { get; init; }

    public bool AllowAgentDrop { get; init; }

    public bool AllowRedisSet { get; init; }

    public bool AllowRedisExpire { get; init; }

    public bool AllowRedisDelete { get; init; }

    public bool AllowRabbitMqPublish { get; init; }

    public bool AllowRabbitMqConsume { get; init; }

    public bool IsProduction => string.Equals(Environment, "Production", StringComparison.OrdinalIgnoreCase);

    public bool IsRedis => HasProvider("Redis");

    public bool IsRabbitMq => HasProvider("RabbitMq");

    public bool IsMongo => HasProvider("MongoDb");

    /// <summary>SQLite, MySQL and PostgreSQL: the providers with agent insert, update and DDL.</summary>
    public bool IsSql => HasProvider("Sqlite") || HasProvider("MySql") || HasProvider("PostgreSql");

    public string Display => $"{(Name ?? Id ?? "")} \u00b7 {Environment ?? ""}";

    private bool HasProvider(string name) => string.Equals(Provider, name, StringComparison.OrdinalIgnoreCase);
}
