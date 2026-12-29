using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Eling.Backend.Endpoints;
using Eling.Core.Audit;
using Eling.Core.Database;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Eling.Backend.Tests;

/// <summary>
/// A connection's group is the reader's own folder, stored with the
/// connection on the server. These tests pin the wire rules: create sets it,
/// an update that names it replaces it, blank text clears it, and an update
/// that omits it leaves it alone.
/// </summary>
public sealed class DatabaseConnectionGroupTests : IAsyncLifetime
{
    private readonly string _root =
        Path.Combine(Path.GetTempPath(), "eling-db-group-" + Guid.NewGuid().ToString("N"));

    private WebApplication _app = null!;
    private HttpClient _client = null!;
    private JsonDatabaseConnectionStore _store = null!;
    private string _sqliteFile = null!;

    public async Task InitializeAsync()
    {
        Directory.CreateDirectory(_root);
        var registryPath = Path.Combine(_root, "databases.json");
        _sqliteFile = Path.Combine(_root, "group.db");
        _store = new JsonDatabaseConnectionStore(registryPath);

        var builder = WebApplication.CreateSlimBuilder();
        builder.Services.AddLogging();
        builder.Services.AddSingleton<IAuditLogger>(NullAuditLogger.Instance);
        builder.Services.AddSingleton<IDatabaseConnectionStore>(_store);
        builder.Services.AddSingleton<IDatabaseReadCache>(sp => new JsonDatabaseReadCache(
            _root,
            sp.GetRequiredService<ILogger<JsonDatabaseReadCache>>()));
        builder.Services.AddSingleton<IDatabaseReadService>(sp => new DatabaseReadService(
            sp.GetRequiredService<IDatabaseReadCache>(),
            sp.GetRequiredService<ILogger<DatabaseReadService>>()));
        builder.Services.AddSingleton<IRedisConnectionPool>(new RedisConnectionPool());
        builder.Services.AddSingleton<IElasticsearchReadService>(new StubElasticsearchReadService());
        builder.Services.AddSingleton(sp => new ElasticsearchDocCountCache(sp.GetRequiredService<IElasticsearchReadService>().CountDocsByIndexAsync, TimeProvider.System));
        builder.Services.AddSingleton<IElasticsearchClientCache>(new ElasticsearchClientCache(TimeSpan.FromDays(30)));
        builder.Services.AddSingleton<IRedisReadCache>(sp => new JsonRedisReadCache(
            _root,
            sp.GetRequiredService<ILogger<JsonRedisReadCache>>()));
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

    private static StringContent Json(string body) =>
        new(body, Encoding.UTF8, "application/json");

    private string CreateBody(string? group) => $$"""
        {
          "name": "manual@local",
          "provider": "Sqlite",
          "environment": "Development",
          "allowAgentMutations": false,
          "requireApprovalForMutations": true,
          "manual": { "filePath": "{{_sqliteFile.Replace("\\", "\\\\")}}" }{{(group is null ? "" : $",\n  \"group\": \"{group}\"")}}
        }
        """;

    private async Task<string> CreateAsync(string? group)
    {
        var created = await _client.PostAsync("/api/databases", Json(CreateBody(group)));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        return JsonDocument.Parse(await created.Content.ReadAsStringAsync())
            .RootElement.GetProperty("id").GetString()!;
    }

    private async Task<DatabaseConnection> UpdateAsync(string id, string updateBody)
    {
        var res = await _client.PutAsync($"/api/databases/{id}", Json(updateBody));
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        return Assert.Single(await _store.ListAsync(CancellationToken.None));
    }

    [Fact]
    public async Task Create_WithAGroup_StoresItAndAnswersIt()
    {
        var created = await _client.PostAsync("/api/databases", Json(CreateBody(" work ")));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);

        using var doc = JsonDocument.Parse(await created.Content.ReadAsStringAsync());
        Assert.Equal("work", doc.RootElement.GetProperty("group").GetString());
        Assert.Equal("work", Assert.Single(await _store.ListAsync(CancellationToken.None)).Group);
    }

    [Fact]
    public async Task Update_WithAGroup_ReplacesIt()
    {
        var id = await CreateAsync("work");

        var stored = await UpdateAsync(id, """
            { "name": "manual@local", "environment": "Development", "group": "personal" }
            """);

        Assert.Equal("personal", stored.Group);
    }

    [Fact]
    public async Task Update_WithABlankGroup_ClearsIt()
    {
        var id = await CreateAsync("work");

        var stored = await UpdateAsync(id, """
            { "name": "manual@local", "environment": "Development", "group": "  " }
            """);

        Assert.Null(stored.Group);
    }

    [Fact]
    public async Task Update_WithoutAGroup_KeepsIt()
    {
        var id = await CreateAsync("work");

        var stored = await UpdateAsync(id, """
            { "name": "renamed", "environment": "Development" }
            """);

        Assert.Equal("work", stored.Group);
        Assert.Equal("renamed", stored.Name);
    }
}
