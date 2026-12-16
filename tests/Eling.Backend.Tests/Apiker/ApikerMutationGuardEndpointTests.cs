using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text.Json;
using Eling.Backend.Apiker;
using Eling.Backend.Bootstrap;
using Eling.Backend.Mcp.Tools;
using Eling.Core.Apiker;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;

namespace Eling.Backend.Tests.Apiker;

// CreateSelfContained sets the process-global ELING_* data/skills dirs, so this
// class must join the serial collection that owns those variables.
[Collection(ElingDataDirCollection.Name)]
public sealed class ApikerMutationGuardEndpointTests : IAsyncLifetime, IDisposable
{
    private static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web);

    private WebApplication? _app;
    private HttpClient? _client;

    public async Task InitializeAsync()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();

        _app = TestAppBuilder.CreateSelfContained(dashboardPort: port);
        await _app.StartAsync();
        _client = new HttpClient(new EnvelopeTestHandler { InnerHandler = new HttpClientHandler() })
        {
            BaseAddress = new Uri($"http://127.0.0.1:{port}")
        };
        Seed();
    }

    /// <summary>
    /// One module with a guarded and an unguarded environment, and a POST plus
    /// a GET request, so the guard can be told apart from the method itself.
    /// </summary>
    private void Seed()
    {
        var store = _app!.Services.GetRequiredService<JsonApikerStore>();
        var now = DateTimeOffset.UtcNow;
        store.Update(current => current with
        {
            Modules = [.. current.Modules, new ApikerModule("mod-1", "Prod Module", null, null, 0, now, now)],
            Environments =
            [
                .. current.Environments,
                new ApikerEnvironment("env-guard", "mod-1", "Production", "https://api.example.com", [], true, now, now,
                    BlocksMutations: true),
                new ApikerEnvironment("env-open", "mod-1", "Staging", "https://staging.example.com", [], false, now, now)
            ],
            Requests =
            [
                .. current.Requests,
                new ApikerRequest("req-post", "mod-1", "create order",
                    [new ApikerHttpStep("http", "POST", "/orders", [], "{}")], "manual", null, null, now, now),
                new ApikerRequest("req-get", "mod-1", "list orders",
                    [new ApikerHttpStep("http", "GET", "/orders", [], null)], "manual", null, null, now, now)
            ]
        });
    }

    [Fact]
    public async Task Run_IsRefused_WhenTheEnvironmentHasTheMutationGuard()
    {
        var response = await _client!.PostAsJsonAsync("/api/apiker/run",
            new ApikerRunRequest(RequestId: "req-post", Env: "Production"), WebJson);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        Assert.Contains("mutation guard", body);
        Assert.Contains("Production", body);
        Assert.Contains("POST", body);
    }

    [Fact]
    public async Task RunCurl_IsRefused_ForAMutation_ButAllowedForASafeMethodOrAnUnflaggedEnvironment()
    {
        var refused = await _client!.PostAsJsonAsync("/api/apiker/run/curl",
            new ApikerRunRequest(RequestId: "req-post", Env: "Production"), WebJson);
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);

        var safe = await _client.PostAsJsonAsync("/api/apiker/run/curl",
            new ApikerRunRequest(RequestId: "req-get", Env: "Production"), WebJson);
        Assert.Equal(HttpStatusCode.OK, safe.StatusCode);

        var unflagged = await _client.PostAsJsonAsync("/api/apiker/run/curl",
            new ApikerRunRequest(RequestId: "req-post", Env: "Staging"), WebJson);
        Assert.Equal(HttpStatusCode.OK, unflagged.StatusCode);
    }

    [Fact]
    public async Task McpRun_IsRefused_WithTheGuardMessage()
    {
        var services = _app!.Services;
        var tool = new ApikerRunTool(
            services.GetRequiredService<JsonApikerStore>(),
            services.GetRequiredService<ApikerConfigStore>(),
            services.GetRequiredService<ApikerHttpExecutor>());

        var result = await tool.RunAsync(requestId: "req-post", env: "Production");

        Assert.False(result.Ok);
        Assert.Equal("mutation_blocked", result.Code);
        Assert.Contains("mutation guard", result.Error);
        Assert.Contains("Production", result.Error);
    }

    public Task DisposeAsync() => Task.CompletedTask;

    public void Dispose()
    {
        _client?.Dispose();
        if (_app is not null)
        {
            _app.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }
    }
}
