using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Eling.Backend.Endpoints;
using Eling.Core.Audit;
using Eling.Core.Database;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Eling.Backend.Tests;

/// <summary>
/// The "show indices as data views" setting is stored with an Elasticsearch connection only:
/// create and update carry it, an update that omits it keeps it, and another provider never holds it.
/// </summary>
public sealed class DatabaseShowIndicesAsDataViewsTests : IAsyncLifetime
{
    private readonly string _root = Path.Combine(AppContext.BaseDirectory, "eling-db-views-" + Guid.NewGuid().ToString("N"));

    private WebApplication _app = null!;
    private HttpClient _client = null!;
    private JsonDatabaseConnectionStore _store = null!;

    public async Task InitializeAsync()
    {
        Directory.CreateDirectory(_root);
        _store = new JsonDatabaseConnectionStore(Path.Combine(_root, "databases.json"));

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

    private static StringContent Json(string body) => new(body, Encoding.UTF8, "application/json");

    private async Task<string> CreateAsync(string provider, string connectionString, string? extra = null)
    {
        var body = $$"""
            {
              "name": "search@local",
              "provider": "{{provider}}",
              "environment": "Development",
              "allowAgentMutations": false,
              "requireApprovalForMutations": true,
              "connectionString": "{{connectionString}}"{{(extra is null ? "" : ",\n  " + extra)}}
            }
            """;
        var created = await _client.PostAsync("/api/databases", Json(body));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        return JsonDocument.Parse(await created.Content.ReadAsStringAsync()).RootElement.GetProperty("id").GetString()!;
    }

    [Fact]
    public async Task Create_ElasticsearchWithTheSetting_StoresAndAnswersIt()
    {
        var id = await CreateAsync("Elasticsearch", "http://127.0.0.1:9200/", "\"showIndicesAsDataViews\": true");

        var stored = Assert.Single(await _store.ListAsync(CancellationToken.None));
        Assert.Equal(id, stored.Id);
        Assert.True(stored.ShowIndicesAsDataViews);
    }

    [Fact]
    public async Task Create_WithoutTheSetting_DefaultsToOff()
    {
        await CreateAsync("Elasticsearch", "http://127.0.0.1:9200/");

        Assert.False(Assert.Single(await _store.ListAsync(CancellationToken.None)).ShowIndicesAsDataViews);
    }

    [Fact]
    public async Task Create_AnotherProviderNeverHoldsTheSetting()
    {
        await CreateAsync("Redis", "redis://127.0.0.1:6379/0", "\"showIndicesAsDataViews\": true");

        Assert.False(Assert.Single(await _store.ListAsync(CancellationToken.None)).ShowIndicesAsDataViews);
    }

    [Fact]
    public async Task Update_OmittingTheSetting_KeepsIt_AndFalseTurnsItOff()
    {
        var id = await CreateAsync("Elasticsearch", "http://127.0.0.1:9200/", "\"showIndicesAsDataViews\": true");

        var kept = await _client.PutAsync($"/api/databases/{id}", Json("""{ "name": "search@local", "environment": "Development" }"""));
        Assert.Equal(HttpStatusCode.OK, kept.StatusCode);
        Assert.True(Assert.Single(await _store.ListAsync(CancellationToken.None)).ShowIndicesAsDataViews);

        var off = await _client.PutAsync($"/api/databases/{id}", Json("""{ "name": "search@local", "environment": "Development", "showIndicesAsDataViews": false }"""));
        Assert.Equal(HttpStatusCode.OK, off.StatusCode);
        Assert.False(Assert.Single(await _store.ListAsync(CancellationToken.None)).ShowIndicesAsDataViews);
    }

    [Fact]
    public async Task Create_ElasticsearchWithDataViews_StoresThemNormalized()
    {
        var id = await CreateAsync("Elasticsearch", "http://127.0.0.1:9200/",
            "\"dataViews\": [{ \"name\": \"\", \"pattern\": \"traces-app*, app-*\" }, { \"name\": \"Logs\", \"pattern\": \"logs-app*\" }]");

        var stored = Assert.Single(await _store.ListAsync(CancellationToken.None));
        Assert.Equal(id, stored.Id);
        Assert.Equal(
            new[] { new ElasticsearchDataView("traces-app*,app-*", "traces-app*,app-*"), new ElasticsearchDataView("Logs", "logs-app*") },
            stored.DataViews!.ToArray());
    }

    [Fact]
    public async Task Create_ElasticsearchWithASystemPattern_IsRefused()
    {
        var body = """
            { "name": "search@local", "provider": "Elasticsearch", "environment": "Development",
              "connectionString": "http://127.0.0.1:9200/",
              "dataViews": [{ "name": "", "pattern": ".kibana*" }] }
            """;

        var response = await _client.PostAsync("/api/databases", Json(body));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Empty(await _store.ListAsync(CancellationToken.None));
    }

    [Fact]
    public async Task Update_OmittingDataViews_KeepsThem_AndAnotherProviderHoldsNone()
    {
        var id = await CreateAsync("Elasticsearch", "http://127.0.0.1:9200/",
            "\"dataViews\": [{ \"name\": \"Apps\", \"pattern\": \"app-*\" }]");

        var kept = await _client.PutAsync($"/api/databases/{id}", Json("""{ "name": "search@local", "environment": "Development" }"""));
        Assert.Equal(HttpStatusCode.OK, kept.StatusCode);
        Assert.Equal("Apps", Assert.Single(Assert.Single(await _store.ListAsync(CancellationToken.None)).DataViews!).Name);

        await CreateAsync("Redis", "redis://127.0.0.1:6379/0", "\"dataViews\": [{ \"name\": \"\", \"pattern\": \"app-*\" }]");
        var redis = (await _store.ListAsync(CancellationToken.None)).Single(c => c.Provider == DatabaseProvider.Redis);
        Assert.Empty(redis.DataViews ?? []);
    }
}
