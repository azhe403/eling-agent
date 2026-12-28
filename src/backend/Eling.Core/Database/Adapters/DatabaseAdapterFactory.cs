using Eling.Core.Database;

namespace Eling.Core.Database.Adapters;

public static class DatabaseAdapterFactory
{
    public static IDatabaseAdapter CreateAdapter(DatabaseConnection connection)
    {
        ArgumentNullException.ThrowIfNull(connection);
        return connection.Provider switch
        {
            DatabaseProvider.Sqlite => new SqliteDatabaseAdapter(connection),
            DatabaseProvider.MySql => new MySqlDatabaseAdapter(connection),
            DatabaseProvider.PostgreSql => new PostgreSqlDatabaseAdapter(connection),
            DatabaseProvider.RabbitMq => throw new NotSupportedException(RabbitMqRequirement.NotSql(connection, "use the rmq_* tools (rmq_list, rmq_inspect, rmq_peek, rmq_consume, rmq_publish)")),
            _ => throw new NotSupportedException($"Provider '{connection.Provider}' is not supported.")
        };
    }
}
