using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Eling.Backend.Endpoints;
using Eling.Backend.Mcp.Tools;
using Eling.Core.Audit;
using Eling.Core.Database;
using Eling.Core.Database.Mongo;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Eling.Backend.Tests;

/// <summary>The /mongo routes and mongo_* tools over a stubbed read service: gates, failure mapping and arguments.</summary>
public sealed class DatabaseMongoEndpointTests : IAsyncLifetime
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "eling-mongo-endpoints-" + Guid.NewGuid().ToString("N"));
    private readonly StubMongoReadService _mongo = new();
    private readonly StubMongoWriteService _writes = new();
    private JsonDatabaseConnectionStore _store = null!;
    private WebApplication _app = null!;
    private HttpClient _client = null!;
    private string _mongoId = null!;
    private string _sqliteId = null!;

    public async Task InitializeAsync()
    {
        Directory.CreateDirectory(_root);
        _store = new JsonDatabaseConnectionStore(Path.Combine(_root, "databases.json"));
        var mongo = DatabaseConnection.Create("m", DatabaseProvider.MongoDb, "mongodb://db/shop", DatabaseEnvironment.Development);
        var sqlite = DatabaseConnection.Create("s", DatabaseProvider.Sqlite, "Data Source=x.db", DatabaseEnvironment.Development);
        await _store.UpsertAsync(mongo);
        await _store.UpsertAsync(sqlite);
        _mongoId = mongo.Id;
        _sqliteId = sqlite.Id;

        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddSingleton<IDatabaseConnectionStore>(_store);
        builder.Services.AddSingleton<IAuditLogger>(NullAuditLogger.Instance);
        builder.Services.AddSingleton<IMongoReadService>(_mongo);
        builder.Services.AddSingleton<IMongoWriteService>(_writes);
        _app = builder.Build();
        _app.MapDatabaseMongoEndpoints();
        await _app.StartAsync();
        _client = _app.GetTestClient();
    }

    public async Task DisposeAsync()
    {
        await _app.DisposeAsync();
        Directory.Delete(_root, recursive: true);
    }

    [Fact]
    public async Task Find_PassesEveryClause()
    {
        var response = await _client.PostAsJsonAsync($"/api/databases/{_mongoId}/mongo/find",
            new { database = "shop", collection = "orders", filter = "{a: 1}", sort = "{a: -1}", skip = 5, limit = 10 });

        response.EnsureSuccessStatusCode();
        Assert.Equal(new MongoFindRequest("shop", "orders", "{a: 1}", null, "{a: -1}", 5, 10), _mongo.LastFind);
    }

    [Fact]
    public async Task AnotherProvider_IsRefused()
    {
        var response = await _client.GetAsync($"/api/databases/{_sqliteId}/mongo/databases");
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("requires MongoDB", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task UnknownConnection_IsNotFound() =>
        Assert.Equal(HttpStatusCode.NotFound, (await _client.GetAsync("/api/databases/nope/mongo/databases")).StatusCode);

    [Theory]
    [InlineData(MongoFailureKind.BadRequest, HttpStatusCode.BadRequest)]
    [InlineData(MongoFailureKind.Unauthenticated, HttpStatusCode.BadGateway)]
    [InlineData(MongoFailureKind.Unavailable, HttpStatusCode.ServiceUnavailable)]
    public async Task Failure_MapsToItsStatus(MongoFailureKind kind, HttpStatusCode expected)
    {
        _mongo.Failure = new MongoOperationException(kind, "safe text", new InvalidOperationException("host secret"));
        var response = await _client.GetAsync($"/api/databases/{_mongoId}/mongo/databases");
        Assert.Equal(expected, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        Assert.Contains("safe text", body);
        Assert.DoesNotContain("host secret", body);
    }

    [Fact]
    public async Task FindTool_TakesAnObjectOrTextClause()
    {
        var tool = new MongoFindTool(_store, _mongo, NullAuditLogger.Instance);
        await tool.FindAsync(
            _mongoId,
            "orders",
            filter: JsonSerializer.SerializeToElement("{_id: ObjectId('507f1f77bcf86cd799439011')}"),
            sort: JsonSerializer.SerializeToElement(new { a = 1 }));

        Assert.Equal("{_id: ObjectId('507f1f77bcf86cd799439011')}", _mongo.LastFind!.Filter);
        Assert.Equal("""{"a":1}""", _mongo.LastFind.Sort);
        Assert.Null(_mongo.LastFind.Projection);
    }

    [Fact]
    public async Task CountTool_RefusesAnotherProvider()
    {
        var tool = new MongoCountTool(_store, _mongo, NullAuditLogger.Instance);
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => tool.CountAsync(_sqliteId, "orders"));
        Assert.Contains("mongo_count requires MongoDB", ex.Message);
    }

    [Fact]
    public async Task Writes_PassTheirText_AndDeleteTakesOneDocument()
    {
        var url = $"/api/databases/{_mongoId}/mongo";
        (await _client.PostAsJsonAsync($"{url}/insert", new { database = "shop", collection = "c", document = "{a: 1}" })).EnsureSuccessStatusCode();
        Assert.Equal(new MongoInsertRequest("shop", "c", "{a: 1}"), _writes.Last);
        (await _client.PostAsJsonAsync($"{url}/replace", new { database = "shop", collection = "c", original = "{_id: 1}", edited = "{_id: 1, a: 1}" })).EnsureSuccessStatusCode();
        Assert.Equal(new MongoReplaceRequest("shop", "c", "{_id: 1}", "{_id: 1, a: 1}"), _writes.Last);
        (await _client.PostAsJsonAsync($"{url}/delete", new { database = "shop", collection = "c", filter = "{_id: 1}" })).EnsureSuccessStatusCode();
        Assert.Equal(new MongoDeleteRequest("shop", "c", "{_id: 1}", 1), _writes.Last);
    }

    [Theory]
    [InlineData(MongoFailureKind.Forbidden, HttpStatusCode.Forbidden)]
    [InlineData(MongoFailureKind.Conflict, HttpStatusCode.Conflict)]
    public async Task WriteFailure_MapsToItsStatus(MongoFailureKind kind, HttpStatusCode expected)
    {
        _writes.Failure = new MongoOperationException(kind, "safe text");
        var response = await _client.PostAsJsonAsync($"/api/databases/{_mongoId}/mongo/insert", new { collection = "c", document = "{}" });
        Assert.Equal(expected, response.StatusCode);
    }
}
