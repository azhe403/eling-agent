using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Eling.Backend.Endpoints;
using Eling.Backend.Services;
using Eling.Core.Database.SqlFiles;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Eling.Backend.Tests;

public sealed class SqlFileEndpointTests : IAsyncLifetime
{
    private readonly string _root =
        Path.Combine(Path.GetTempPath(), "eling-sql-endpoints-" + Guid.NewGuid().ToString("N"));

    private WebApplication _app = null!;
    private HttpClient _client = null!;
    private ISqlFileStore _store = null!;

    public async Task InitializeAsync()
    {
        Directory.CreateDirectory(_root);
        _store = new SqlFileStore(Path.Combine(_root, "sql-files.json"));
        var builder = WebApplication.CreateSlimBuilder();
        builder.Services.AddSingleton(_store);
        builder.Services.AddSingleton(new SqlFileBroadcaster(_store));
        builder.WebHost.UseTestServer();
        _app = builder.Build();
        _app.MapSqlFileRoutes();
        await _app.StartAsync();
        _client = _app.CreateEnvelopeClient();
    }

    public async Task DisposeAsync()
    {
        _client.Dispose();
        await _app.DisposeAsync();
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    private static StringContent Json(object body)
        => new(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");

    [Fact]
    public async Task Create_UsesGeneratedName_AndListReturnsIt()
    {
        var response = await _client.PostAsync("/api/db/sql-files",
            Json(new { name = "", sql = "SELECT 1", connectionId = "mysql", database = (string?)null, expectedVersion = (int?)null }));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var list = await _client.GetFromJsonAsync<JsonElement>("/api/db/sql-files");
        Assert.Equal(1, list.GetArrayLength());
        Assert.Equal("New SQL 1", list[0].GetProperty("name").GetString());
    }

    [Fact]
    public async Task Update_WithStaleVersion_AnswersConflict()
    {
        var created = await _client.PostAsync("/api/db/sql-files",
            Json(new { name = "Report", sql = "SELECT 1", connectionId = (string?)null, database = (string?)null, expectedVersion = (int?)null }));
        var row = await created.Content.ReadFromJsonAsync<JsonElement>();
        var id = row.GetProperty("id").GetString()!;

        var stale = await _client.PutAsync("/api/db/sql-files/" + id,
            Json(new { name = "Report", sql = "SELECT 3", connectionId = (string?)null, database = (string?)null, expectedVersion = 1 }));
        Assert.Equal(HttpStatusCode.OK, stale.StatusCode);

        var conflict = await _client.PutAsync("/api/db/sql-files/" + id,
            Json(new { name = "Report", sql = "SELECT 4", connectionId = (string?)null, database = (string?)null, expectedVersion = 1 }));
        Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
    }

    [Fact]
    public async Task Delete_RemovesTheFile()
    {
        var created = await _client.PostAsync("/api/db/sql-files",
            Json(new { name = "Temp", sql = "SELECT 1", connectionId = (string?)null, database = (string?)null, expectedVersion = (int?)null }));
        var row = await created.Content.ReadFromJsonAsync<JsonElement>();
        var id = row.GetProperty("id").GetString()!;

        var deleted = await _client.DeleteAsync("/api/db/sql-files/" + id);
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        Assert.Empty((await _client.GetFromJsonAsync<JsonElement>("/api/db/sql-files")).EnumerateArray());
    }
}
