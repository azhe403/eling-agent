using System;
using System.Collections.Generic;

namespace Eling.Desktop.Models;

/// <summary>
/// One registered database connection, as the shared <c>/api/databases</c>
/// endpoint answers it. Provider and environment stay strings because the
/// backend serializes the enums as their names; the helpers below are the one
/// place that maps them to display text.
/// </summary>
public sealed record DatabaseConnectionDto(
    string Id,
    string Name,
    string? Provider,
    string? Environment,
    bool HasConnectionString = false,
    bool AllowAgentMutations = false,
    bool RequireApprovalForMutations = false,
    bool IsServerLevel = false,
    string? Group = null,
    bool ReadOnly = false,
    bool AllowAgentInsert = false,
    bool AllowAgentUpdate = false,
    bool AllowAgentDelete = false,
    DatabaseConnectionDetailsDto? Details = null,
    bool AllowRedisSet = false,
    bool AllowRedisExpire = false,
    bool AllowRedisDelete = false,
    bool AllowAgentDdl = false,
    bool AllowAgentDrop = false,
    bool ShowIndicesAsDataViews = false,
    IReadOnlyList<EsDataViewDto>? DataViews = null)
{
    public bool IsSqlite => string.Equals(Provider, "Sqlite", StringComparison.OrdinalIgnoreCase);

    public bool IsMySql => string.Equals(Provider, "MySql", StringComparison.OrdinalIgnoreCase);

    public bool IsPostgreSql => string.Equals(Provider, "PostgreSql", StringComparison.OrdinalIgnoreCase);

    public bool IsRedis => string.Equals(Provider, "Redis", StringComparison.OrdinalIgnoreCase);

    public bool IsElasticsearch => string.Equals(Provider, "Elasticsearch", StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether this page can browse and query the connection.</summary>
    public bool IsSql => IsSqlite || IsMySql || IsPostgreSql;

    public bool IsProduction => string.Equals(Environment, "Production", StringComparison.OrdinalIgnoreCase);

    public string ProviderDisplay => Provider switch
    {
        "Sqlite" => "SQLite",
        "MySql" => "MySQL",
        "PostgreSql" => "PostgreSQL",
        "Redis" => "Redis",
        "Elasticsearch" => "Elasticsearch",
        "MongoDb" => "MongoDB",
        null or "" => "Database",
        _ => Provider!,
    };

    public string EnvironmentDisplay => string.IsNullOrWhiteSpace(Environment) ? "Development" : Environment!;

    /// <summary>What writes may do here, in one line for the page header.</summary>
    public string WritePolicyText
    {
        get
        {
            if (!IsSql) return "Read-only on this page";
            if (ReadOnly) return "Read-only connection";
            if (RequireApprovalForMutations) return "Writes need approval";
            if (AllowAgentMutations) return "Writes allowed";
            return "Writes through the SQL editor";
        }
    }

    /// <summary>The address line under the name, built from what the backend exposes.</summary>
    public string Subtitle
    {
        get
        {
            var parts = new List<string> { ProviderDisplay, EnvironmentDisplay };
            if (Details is { } details)
            {
                if (!string.IsNullOrWhiteSpace(details.Host))
                {
                    parts.Add(details.Port is > 0 ? $"{details.Host}:{details.Port}" : details.Host!);
                }
                else if (!string.IsNullOrWhiteSpace(details.FilePath))
                {
                    parts.Add(details.FilePath!);
                }
            }
            else if (IsServerLevel)
            {
                parts.Add("server-level");
            }

            return string.Join(" \u00b7 ", parts);
        }
    }
}
