using System.Collections.Generic;
using Eling.Desktop.Models;

namespace Eling.Desktop.Services;

/// <summary>
/// The approval rules both the desktop and the dashboard apply: which Redis
/// operations a connection may be auto-allowed, and nothing more.
/// </summary>
public static class ApprovalRules
{
    public static readonly string[] AllOperations = ["redis.set", "redis.expire", "redis.delete"];

    /// <summary>
    /// Only a Redis connection, never a Production one, and only the operations
    /// its own permission flags allow. The server refuses anything else, so the
    /// form must never offer it.
    /// </summary>
    public static IReadOnlyList<string> PermittedOperations(ApprovalConnectionDto? connection)
    {
        if (connection is null) return [];
        if (!string.Equals(connection.Provider, "Redis", System.StringComparison.OrdinalIgnoreCase)) return [];
        if (connection.IsProduction) return [];

        var permitted = new List<string>();
        if (connection.AllowRedisSet) permitted.Add("redis.set");
        if (connection.AllowRedisExpire) permitted.Add("redis.expire");
        if (connection.AllowRedisDelete) permitted.Add("redis.delete");
        return permitted;
    }
}
