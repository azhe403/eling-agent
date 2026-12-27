using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Eling.Core.Database;
using Eling.Core.Database.SqlFiles;
using Eling.Core.Database.SqlCompletion;
using Eling.Desktop.Models;

namespace Eling.Desktop.Services;

/// <summary>
/// Managing database connections. These bodies can carry a password, so failures are
/// logged by status only.
/// </summary>
public sealed partial class ElingApiClient
{
    private const string DatabaseRoot = "api/databases";

    public Task<ApiResult<object>> CreateDatabaseConnectionAsync(object body, CancellationToken cancellationToken = default) =>
        CallAsync<object>("CreateDatabaseConnection", HttpMethod.Post, DatabaseRoot, body, cancellationToken);

    public Task<ApiResult<object>> UpdateDatabaseConnectionAsync(string id, object body, CancellationToken cancellationToken = default) =>
        CallAsync<object>("UpdateDatabaseConnection", HttpMethod.Put, DatabaseUrl(id), body, cancellationToken);

    public Task<ApiResult<object>> DeleteDatabaseConnectionAsync(string id, CancellationToken cancellationToken = default) =>
        CallAsync<object>("DeleteDatabaseConnection", HttpMethod.Delete, DatabaseUrl(id), null, cancellationToken);

    public Task<ApiResult<DatabaseTestDto>> TestNewDatabaseConnectionAsync(object body, CancellationToken cancellationToken = default) =>
        CallAsync<DatabaseTestDto>("TestNewDatabaseConnection", HttpMethod.Post, $"{DatabaseRoot}/test-connection", body, cancellationToken);

    /// <summary>Tests a stored connection; a body lays the edited fields over it.</summary>
    public Task<ApiResult<DatabaseTestDto>> TestDatabaseConnectionAsync(string id, object? body, CancellationToken cancellationToken = default) =>
        CallAsync<DatabaseTestDto>("TestDatabaseConnection", HttpMethod.Post, $"{DatabaseUrl(id)}/test", body, cancellationToken);

    public Task<ApiResult<List<string>>> ListNewServerDatabasesAsync(object body, CancellationToken cancellationToken = default) =>
        CallAsync<List<string>>("ListServerDatabases", HttpMethod.Post, $"{DatabaseRoot}/list-databases", body, cancellationToken);

    public Task<ApiResult<List<string>>> ListStoredServerDatabasesAsync(string id, object body, CancellationToken cancellationToken = default) =>
        CallAsync<List<string>>("ListStoredServerDatabases", HttpMethod.Post, $"{DatabaseUrl(id)}/databases", body, cancellationToken);

    public Task<ApiResult<List<DetectedDatabaseDto>>> DetectDatabaseConnectionsAsync(CancellationToken cancellationToken = default) =>
        CallAsync<List<DetectedDatabaseDto>>("DetectDatabaseConnections", HttpMethod.Get, $"{DatabaseRoot}/detect", null, cancellationToken);

    public Task<ApiResult<List<DatabaseImportResultDto>>> ImportDatabaseConnectionsAsync(IReadOnlyList<string> settingsKeys, CancellationToken cancellationToken = default) =>
        CallAsync<List<DatabaseImportResultDto>>("ImportDatabaseConnections", HttpMethod.Post, $"{DatabaseRoot}/import", new { settingsKeys }, cancellationToken);

    private const string SqlFileRoot = "api/db/sql-files";

    public Task<ApiResult<List<SqlFile>>> GetSqlFilesAsync(CancellationToken cancellationToken = default) =>
        CallAsync<List<SqlFile>>("GetSqlFiles", HttpMethod.Get, SqlFileRoot, null, cancellationToken);

    public Task<ApiResult<SqlFile>> CreateSqlFileAsync(SqlFileChangeDto change, CancellationToken cancellationToken = default) =>
        CallAsync<SqlFile>("CreateSqlFile", HttpMethod.Post, SqlFileRoot, change, cancellationToken);

    public Task<ApiResult<SqlFile>> UpdateSqlFileAsync(string id, SqlFileChangeDto change, CancellationToken cancellationToken = default) =>
        CallAsync<SqlFile>("UpdateSqlFile", HttpMethod.Put, $"{SqlFileRoot}/{Uri.EscapeDataString(id)}", change, cancellationToken);

    public Task<ApiResult<object>> DeleteSqlFileAsync(string id, CancellationToken cancellationToken = default) =>
        CallAsync<object>("DeleteSqlFile", HttpMethod.Delete, $"{SqlFileRoot}/{Uri.EscapeDataString(id)}", null, cancellationToken);

    public Task<ApiResult<List<SqlCompletionItem>>> CompleteSqlAsync(
        string connectionId,
        string sql,
        string? database,
        IReadOnlyList<string> lastColumns,
        CancellationToken cancellationToken = default) =>
        CallAsync<List<SqlCompletionItem>>("CompleteSql", HttpMethod.Post, $"{DatabaseUrl(connectionId)}/completions", new { sql, database, lastColumns }, cancellationToken);

    private static string DatabaseUrl(string id) => $"{DatabaseRoot}/{Uri.EscapeDataString(id)}";
}
