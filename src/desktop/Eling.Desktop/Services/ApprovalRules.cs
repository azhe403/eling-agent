using System.Collections.Generic;
using System.Text.Json.Nodes;
using Eling.Desktop.Models;

namespace Eling.Desktop.Services;

/// <summary>
/// The approval rules both the desktop and the dashboard apply: which operations a
/// connection may be auto-allowed, which connections accept agent writes at all,
/// and which requests read as destructive.
/// </summary>
public static class ApprovalRules
{
    /// <summary>
    /// What a connection may be auto-allowed: nothing on Production or read-only,
    /// and only what its own permission flags allow. SQL deletes and drops always ask,
    /// so they are never offered.
    /// </summary>
    public static IReadOnlyList<string> PermittedOperations(ApprovalConnectionDto? connection)
    {
        if (connection is null || connection.IsProduction || connection.ReadOnly) return [];

        var permitted = new List<string>();
        if (connection.IsRedis)
        {
            if (connection.AllowRedisSet) permitted.Add("redis.set");
            if (connection.AllowRedisExpire) permitted.Add("redis.expire");
            if (connection.AllowRedisDelete) permitted.Add("redis.delete");
        }
        else if (connection.IsRabbitMq)
        {
            // A consume always asks, so only publish is ever offered.
            if (connection.AllowRabbitMqPublish) permitted.Add("rmq.publish");
        }
        else if (connection.IsMongo)
        {
            if (connection.AllowAgentInsert) permitted.Add("mongo.insert");
            if (connection.AllowAgentUpdate) permitted.Add("mongo.update");
            if (connection.AllowAgentDelete) permitted.Add("mongo.delete");
        }
        else if (connection.IsSql)
        {
            if (connection.AllowAgentInsert) permitted.Add("db.insert");
            if (connection.AllowAgentUpdate) permitted.Add("db.update");
            // DDL never covers a DROP: that always asks.
            if (connection.AllowAgentDdl) permitted.Add("db.ddl");
        }

        return permitted;
    }

    /// <summary>Whether agents have any write operation on this connection's provider. Elasticsearch has none.</summary>
    public static bool HasAgentWriteOperations(ApprovalConnectionDto connection) =>
        connection.IsSql || connection.IsRedis || connection.IsRabbitMq || connection.IsMongo;

    /// <summary>
    /// Whether approving cannot be undone. A DDL is destructive unless its payload
    /// says it drops nothing; a payload that does not parse counts as destructive.
    /// </summary>
    public static bool IsDestructive(string? operation, JsonObject? payload) => operation switch
    {
        "db.ddl" => ApprovalPayloadReader.Flag(payload, "destructive") != false,
        "redis.delete" or "db.delete" or "rmq.consume" or "mongo.delete" => true,
        _ => false,
    };
}
