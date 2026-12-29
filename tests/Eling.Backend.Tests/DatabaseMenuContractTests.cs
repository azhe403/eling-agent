using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Eling.Backend.Endpoints;
using Eling.Backend.Mcp.Tools;
using Eling.Core.Approval;
using Eling.Core.Audit;
using Eling.Core.Database;
using Eling.Core.Database.Writes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Eling.Backend.Tests;

/// <summary>
/// The backend contract the Databases menu of BOTH clients consumes: the
/// per-operation permission flags on the connection DTOs, the read-only and
/// statement guards on the write/read routes, and the MCP list view carrying
/// the same permission fields as the REST view.
/// </summary>
public sealed class DatabaseMenuContractTests : IAsyncLifetime
{
    private readonly string _root =
        Path.Combine(Path.GetTempPath(), "eling-db-menu-" + Guid.NewGuid().ToString("N"));

    private WebApplication _app = null!;
    private HttpClient _client = null!;
    private JsonDatabaseConnectionStore _store = null!;
    private ToolApprovalStore _approvals = null!;
    private string _sqliteFile = null!;

    public async Task InitializeAsync()
    {
        Directory.CreateDirectory(_root);
        _sqliteFile = Path.Combine(_root, "menu.db");
        _store = new JsonDatabaseConnectionStore(Path.Combine(_root, "databases.json"));
        _approvals = new ToolApprovalStore(Path.Combine(_root, "approvals"), TimeProvider.System);

        var builder = WebApplication.CreateSlimBuilder();
        builder.Services.AddLogging();
        builder.Services.AddSingleton<IAuditLogger>(NullAuditLogger.Instance);
        builder.Services.AddSingleton<IDatabaseConnectionStore>(_store);
        builder.Services.AddSingleton<IToolApprovalStore>(_approvals);
        builder.Services.AddSingleton<IDatabaseReadCache>(sp => new JsonDatabaseReadCache(
            _root,
            sp.GetRequiredService<ILogger<JsonDatabaseReadCache>>()));
        builder.Services.AddSingleton<IDatabaseReadService>(sp => new DatabaseReadService(
            sp.GetRequiredService<IDatabaseReadCache>(),
            sp.GetRequiredService<ILogger<DatabaseReadService>>()));
        // The route table binds these services as handler parameters even when
        // a test never reaches them, so the host has to resolve them.
        builder.Services.AddSingleton<IRedisConnectionPool>(new RedisConnectionPool());
        builder.Services.AddSingleton<IRedisReadCache>(sp => new JsonRedisReadCache(
            _root,
            sp.GetRequiredService<ILogger<JsonRedisReadCache>>()));
        builder.Services.AddSingleton<IElasticsearchReadService>(new StubElasticsearchReadService());
        builder.Services.AddSingleton(sp => new ElasticsearchDocCountCache(sp.GetRequiredService<IElasticsearchReadService>().CountDocsByIndexAsync, TimeProvider.System));
        builder.Services.AddSingleton<IElasticsearchClientCache>(new ElasticsearchClientCache(TimeSpan.FromDays(30)));
        var scanner = new AppSettingsConnectionScanner(_root);
        builder.Services.AddSingleton(scanner);
        builder.Services.AddSingleton(new Eling.Backend.Database.DatabaseConnectionImporter(scanner, _store));
        builder.Services.ConfigureHttpJsonOptions(options =>
        {
            options.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
            options.SerializerOptions.Converters.Add(new JsonStringEnumConverter());
        });
        builder.WebHost.UseTestServer();
        _app = builder.Build();
        _app.MapDatabaseEndpoints();
        await _app.StartAsync();
        _client = _app.CreateEnvelopeClient();
    }

    public async Task DisposeAsync()
    {
        _client.Dispose();
        await _app.DisposeAsync();
        _store.Dispose();
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    [Fact]
    public async Task Create_WithPerOperationFlags_StoresAndAnswersThem()
    {
        var res = await _client.PostAsync("/api/databases", Json("""
            {
              "name": "flags@local",
              "provider": "Sqlite",
              "environment": "Development",
              "connectionString": "Data Source=flags.db",
              "allowAgentMutations": false,
              "requireApprovalForMutations": true,
              "allowAgentInsert": true,
              "allowAgentUpdate": true,
              "allowAgentDelete": true,
              "readOnly": true
            }
            """));

        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        var body = await res.Content.ReadAsStringAsync();
        // The connection string (and any password in it) never leaves the backend.
        Assert.DoesNotContain("Data Source=", body);

        using var doc = JsonDocument.Parse(body);
        var view = doc.RootElement;
        Assert.True(view.GetProperty("allowAgentInsert").GetBoolean());
        Assert.True(view.GetProperty("allowAgentUpdate").GetBoolean());
        Assert.True(view.GetProperty("allowAgentDelete").GetBoolean());
        Assert.True(view.GetProperty("readOnly").GetBoolean());
        Assert.True(view.GetProperty("hasConnectionString").GetBoolean());

        var stored = Assert.Single(await _store.ListAsync(CancellationToken.None));
        Assert.True(stored.AllowAgentInsert);
        Assert.True(stored.AllowAgentUpdate);
        Assert.True(stored.AllowAgentDelete);
        Assert.True(stored.ReadOnly);
    }

    [Fact]
    public async Task Create_WithoutFlags_LeavesEveryOperationOff()
    {
        var id = await CreateConnection(name: "plain@local");

        var stored = await _store.FindAsync(id);
        Assert.NotNull(stored);
        Assert.False(stored!.AllowAgentInsert);
        Assert.False(stored.AllowAgentUpdate);
        Assert.False(stored.AllowAgentDelete);
        Assert.False(stored.ReadOnly);
    }

    [Fact]
    public async Task Update_TogglesOneFlagAndKeepsTheAbsentOnes()
    {
        var id = await CreateConnection(insert: true, update: true, delete: true);

        var res = await _client.PutAsync($"/api/databases/{id}", Json("""{ "allowAgentInsert": false }"""));

        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var stored = await _store.FindAsync(id);
        Assert.NotNull(stored);
        Assert.False(stored!.AllowAgentInsert);
        Assert.True(stored.AllowAgentUpdate);
        Assert.True(stored.AllowAgentDelete);
    }

    [Fact]
    public async Task Update_StoresDropApartFromCreateAlter()
    {
        var id = await CreateConnection();

        var res = await _client.PutAsync($"/api/databases/{id}", Json("""{ "allowAgentDdl": true }"""));
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var stored = await _store.FindAsync(id);
        Assert.True(stored!.AllowAgentDdl);
        Assert.False(stored.AllowAgentDrop);

        res = await _client.PutAsync($"/api/databases/{id}", Json("""{ "allowAgentDdl": false, "allowAgentDrop": true }"""));
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync());
        Assert.False(doc.RootElement.GetProperty("allowAgentDdl").GetBoolean());
        Assert.True(doc.RootElement.GetProperty("allowAgentDrop").GetBoolean());
        var row = Assert.Single((await new DatabaseListConnectionsTool(_store).ListAsync()).Registered);
        Assert.True(row.AllowAgentDrop);
    }

    [Fact]
    public async Task Update_ClearsAFlagThatWasSetBefore()
    {
        var id = await CreateConnection(insert: true, update: true, delete: true);

        var res = await _client.PutAsync($"/api/databases/{id}", Json("""{ "allowAgentDelete": false }"""));

        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var stored = await _store.FindAsync(id);
        Assert.NotNull(stored);
        Assert.True(stored!.AllowAgentInsert);
        Assert.True(stored.AllowAgentUpdate);
        Assert.False(stored.AllowAgentDelete);
    }

    [Fact]
    public async Task List_CarriesEveryPermissionField()
    {
        await CreateConnection(insert: true, update: false, delete: true, readOnly: true);

        var rows = await _client.GetFromJsonAsync<JsonElement>("/api/databases/");

        var row = Assert.Single(rows.EnumerateArray());
        Assert.True(row.GetProperty("allowAgentInsert").GetBoolean());
        Assert.False(row.GetProperty("allowAgentUpdate").GetBoolean());
        Assert.True(row.GetProperty("allowAgentDelete").GetBoolean());
        Assert.True(row.GetProperty("readOnly").GetBoolean());
    }

    [Fact]
    public async Task McpList_CarriesTheSamePermissionFieldsAsTheRestView()
    {
        await CreateConnection(insert: true, update: false, delete: true, readOnly: true);

        var overview = await new DatabaseListConnectionsTool(_store).ListAsync();

        var row = Assert.Single(overview.Registered);
        Assert.True(row.AllowAgentInsert);
        Assert.False(row.AllowAgentUpdate);
        Assert.True(row.AllowAgentDelete);
        Assert.True(row.ReadOnly);
        // The agent boundary never carries the host or user name.
        Assert.Null(row.Details);
    }

    [Fact]
    public async Task Mutate_OnAReadOnlyConnection_IsRefused()
    {
        var id = await CreateConnection(readOnly: true);

        var res = await _client.PostAsync(
            $"/api/databases/{id}/mutate",
            Json("""{"sql":"DELETE FROM items"}"""));

        Assert.Equal(HttpStatusCode.Forbidden, res.StatusCode);
        var body = await res.Content.ReadAsStringAsync();
        Assert.Contains("read-only", body);
    }

    [Fact]
    public async Task Query_RefusesAMutationStatementAndPointsAtMutate()
    {
        var id = await CreateConnection();

        var res = await _client.PostAsync(
            $"/api/databases/{id}/query",
            Json("""{"sql":"DELETE FROM items"}"""));

        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        var body = await res.Content.ReadAsStringAsync();
        Assert.Contains("mutate", body);
    }

    [Fact]
    public async Task Mutate_RefusesAReadOnlyStatement()
    {
        var id = await CreateConnection();

        var res = await _client.PostAsync(
            $"/api/databases/{id}/mutate",
            Json("""{"sql":"SELECT * FROM items"}"""));

        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
    }

    [Fact]
    public async Task Mutate_ExecutesAWriteOnARealSqliteFile()
    {
        using (var conn = new SqliteConnection($"Data Source={_sqliteFile};Pooling=False"))
        {
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "CREATE TABLE items (id INTEGER PRIMARY KEY, name TEXT)";
            cmd.ExecuteNonQuery();
        }

        var id = await CreateConnection();

        var res = await _client.PostAsync(
            $"/api/databases/{id}/mutate",
            Json("""{"sql":"INSERT INTO items (id, name) VALUES (1, 'a')","maxAffectedRows":10}"""));

        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var body = await res.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(body);
        Assert.Equal(1, doc.RootElement.GetProperty("affectedRows").GetInt32());
        Assert.False(doc.RootElement.GetProperty("truncated").GetBoolean());
    }

    [Fact]
    public async Task Update_ThatChangesPermissions_RevokesTheGrant()
    {
        var id = await CreateConnection(insert: true);
        SaveGrant(id, DatabaseWriteService.InsertOperation);

        var res = await _client.PutAsync($"/api/databases/{id}", Json("""{ "allowAgentInsert": false }"""));

        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Empty(_approvals.GrantsFor(id));
    }

    [Fact]
    public async Task Update_ThatChangesPermissions_ExpiresTheWaitingRequest()
    {
        var id = await CreateConnection(insert: true);
        var request = PendingRequest(id);
        _approvals.Create(request);

        var res = await _client.PutAsync($"/api/databases/{id}", Json("""{ "allowAgentInsert": false }"""));

        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var stored = _approvals.Find(request.Id);
        Assert.NotNull(stored);
        Assert.Equal(ToolApprovalStatus.Expired, stored!.Status);
    }

    [Fact]
    public async Task Update_ThatOnlyRenames_KeepsTheGrant()
    {
        var id = await CreateConnection(insert: true);
        SaveGrant(id, DatabaseWriteService.InsertOperation);

        var res = await _client.PutAsync($"/api/databases/{id}", Json("""{ "name": "renamed@local" }"""));

        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.NotEmpty(_approvals.GrantsFor(id));
    }

    [Fact]
    public async Task Delete_RevokesTheGrant()
    {
        var id = await CreateConnection(insert: true);
        SaveGrant(id, DatabaseWriteService.InsertOperation);

        var res = await _client.DeleteAsync($"/api/databases/{id}");

        Assert.Equal(HttpStatusCode.NoContent, res.StatusCode);
        Assert.Empty(_approvals.GrantsFor(id));
    }

    private void SaveGrant(string connectionId, string operation)
    {
        var now = DateTimeOffset.UtcNow;
        _approvals.SaveGrant(new ToolApprovalGrant(connectionId, [operation], now.AddMinutes(30), now));
    }

    private static ToolApprovalRequest PendingRequest(string connectionId)
    {
        var now = DateTimeOffset.UtcNow;
        return new ToolApprovalRequest(
            Id: Guid.NewGuid().ToString("N"),
            Kind: ToolApprovalKind.Sql,
            Operation: DatabaseWriteService.InsertOperation,
            ConnectionId: connectionId,
            ConnectionName: "menu@local",
            Environment: DatabaseEnvironment.Development,
            Reason: "contract test",
            Payload: "INSERT INTO items (id) VALUES (1)",
            Status: ToolApprovalStatus.Pending,
            CreatedAt: now,
            HeartbeatAt: now,
            DecidedAt: null,
            Approval: null);
    }

    private async Task<string> CreateConnection(
        string name = "menu@local",
        bool insert = false,
        bool update = false,
        bool delete = false,
        bool readOnly = false)
    {
        var connection = DatabaseConnection.Create(
            name,
            DatabaseProvider.Sqlite,
            $"Data Source={_sqliteFile}",
            DatabaseEnvironment.Development,
            allowAgentInsert: insert,
            allowAgentUpdate: update,
            allowAgentDelete: delete,
            readOnly: readOnly);
        await _store.UpsertAsync(connection, CancellationToken.None);
        return connection.Id;
    }

    private static StringContent Json(string body) =>
        new(body, Encoding.UTF8, "application/json");
}
