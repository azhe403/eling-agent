namespace Eling.Core.Database;

/// <summary>
/// The refusals a RabbitMQ connection answers to, worded once so the MCP tools
/// and the dashboard routes say the same thing.
/// </summary>
public static class RabbitMqRequirement
{
    /// <summary>
    /// The refusal for a RabbitMQ-only operation that met a connection of another provider.
    /// </summary>
    /// <param name="connection">The connection that was asked.</param>
    /// <param name="operation">What the caller wanted, e.g. "queue inspection".</param>
    public static string NotRabbitMq(DatabaseConnection connection, string operation) =>
        $"connection '{connection.Id}' is a {connection.Provider} connection; {operation} requires RabbitMQ";

    /// <summary>The refusal for a SQL-only route or tool that met a RabbitMQ broker.</summary>
    public static string NotSql(DatabaseConnection connection, string advice) =>
        $"connection '{connection.Id}' is a RabbitMQ broker; {advice}";

    /// <summary>The refusal when a publish meets a connection whose publish permission is off.</summary>
    public const string PublishNotPermitted =
        "publish is not permitted on this connection; enable 'publish' in the connection settings first";

    /// <summary>The refusal when a consume meets a connection whose consume permission is off.</summary>
    public const string ConsumeNotPermitted =
        "consume is not permitted on this connection; enable 'consume' in the connection settings first";
}
