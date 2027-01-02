namespace Eling.Core.Database.Mongo;

/// <summary>
/// The refusals a MongoDB connection answers to, worded once so the MCP tools
/// and the dashboard routes say the same thing.
/// </summary>
public static class MongoRequirement
{
    /// <summary>What a SQL tool points the caller at instead.</summary>
    public const string UseMongoTools = "use the mongo_* tools (mongo_list, mongo_inspect, mongo_find, mongo_count, mongo_aggregate, mongo_insert, mongo_update, mongo_delete)";

    /// <summary>The refusal for a write on a connection marked read-only.</summary>
    public static string ReadOnly(DatabaseConnection connection) =>
        $"connection '{connection.Id}' is read-only; no write may run on it";

    /// <summary>The refusal for an agent write the connection has not switched on.</summary>
    public static string NotPermitted(DatabaseConnection connection, string operation) =>
        $"connection '{connection.Id}' does not permit {operation}; a person can allow it in the connection's settings on the dashboard";

    /// <summary>The refusal for a MongoDB-only operation that met a connection of another provider.</summary>
    public static string NotMongo(DatabaseConnection connection, string operation) =>
        $"connection '{connection.Id}' is a {connection.Provider} connection; {operation} requires MongoDB";

    /// <summary>The refusal for a SQL-only route or tool that met a MongoDB server.</summary>
    public static string NotSql(DatabaseConnection connection, string advice = UseMongoTools) =>
        $"connection '{connection.Id}' is a MongoDB server; {advice}";
}
