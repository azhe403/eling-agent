namespace Eling.Core.Database;

public interface IDatabaseAdapter
{
    Task<ConnectionTestResult> TestAsync(CancellationToken ct = default);
    Task<QueryResult> QueryAsync(string sql, int maxRows, CancellationToken ct = default, IReadOnlyList<SqlParam>? parameters = null);
    Task<int> ExecuteAsync(string sql, CancellationToken ct = default);

    /// <summary>
    /// Runs one write statement inside an explicit transaction. When the
    /// affected count exceeds <paramref name="maxAffectedRows"/> the
    /// transaction is rolled back and the count is reported uncommitted.
    /// Cancellation is honoured until COMMIT starts; a started commit is
    /// never abandoned half-way.
    /// </summary>
    Task<BoundedExecuteResult> ExecuteBoundedAsync(string sql, int maxAffectedRows, CancellationToken ct = default);

    /// <summary>
    /// The schema of the connection. With no <paramref name="database"/> it is
    /// the schema of the connection's own default database; with one, it is
    /// the schema of that database - which is how a server-level connection
    /// (one without a default database) reaches a single database's tables.
    /// </summary>
    Task<DatabaseSchemaInfo> GetSchemaAsync(string? database = null, CancellationToken ct = default);

    /// <summary>
    /// The databases on the server this connection points at. A provider that
    /// has no such concept returns an empty list.
    /// </summary>
    Task<IReadOnlyList<string>> ListDatabasesAsync(CancellationToken ct = default);
}
