using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using Eling.Backend.Apiker;
using Eling.Backend.Bootstrap;
using Eling.Core.Apiker;
using Microsoft.AspNetCore.Builder;

namespace Eling.Backend.Tests.Apiker;

public sealed class ApikerEndpointsTests : IAsyncLifetime, IDisposable
{
    private static readonly System.Text.Json.JsonSerializerOptions WebJson = new(System.Text.Json.JsonSerializerDefaults.Web);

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
    }

    [Fact]
    public async Task GetTree_EmptyState_ReturnsEmptyTree()
    {
        var tree = await _client!.GetFromJsonAsync<List<ApikerModuleNode>>("/api/apiker/tree", WebJson);

        Assert.Empty(tree!);
    }

    [Fact]
    public async Task CreateModule_ThenChild_ProducesNestedTree()
    {
        var root = await CreateModule("Root", null);
        var child = await CreateModule("Child", root.Id);

        var tree = await _client!.GetFromJsonAsync<List<ApikerModuleNode>>("/api/apiker/tree", WebJson);
        Assert.Equal("Root", Assert.Single(tree!).Name);
        Assert.Equal("Child", Assert.Single(Assert.Single(tree!).Children).Name);
        Assert.Equal(root.Id, child.ParentId);
    }

    [Fact]
    public async Task Config_OutOfRange_ReturnsBadRequest()
    {
        var response = await _client!.PutAsJsonAsync("/api/apiker/config",
            new ApikerConfig(30, 262144, 21, false, [], [], DateTimeOffset.UtcNow), WebJson);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Environment_DefaultNormalized_RoundTrips()
    {
        var module = await CreateModule("EnvModule", null);
        var envs = new[]
        {
            new ApikerEnvironment("e1", module.Id, "dev", "https://api.example.com/v1", [], false, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow),
        };

        var put = await _client!.PutAsJsonAsync($"/api/apiker/modules/{module.Id}/environments",
            new ApikerEnvironmentsRequest(envs), WebJson);
        put.EnsureSuccessStatusCode();

        var after = await _client.GetFromJsonAsync<List<ApikerEnvironment>>(
            $"/api/apiker/modules/{module.Id}/environments", WebJson);
        Assert.True(Assert.Single(after!).IsDefault);
    }

    [Fact]
    public async Task Run_MissingRequest_ReturnsNotFound()
    {
        var response = await _client!.PostAsJsonAsync("/api/apiker/run",
            new ApikerRunRequest(RequestId: "does-not-exist"), WebJson);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    private async Task<ApikerModule> CreateModule(string name, string? parentId)
    {
        var response = await _client!.PostAsJsonAsync("/api/apiker/modules",
            new ApikerModuleRequest(name, parentId), WebJson);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<ApikerModule>(WebJson))!;
    }

    public async Task DisposeAsync()
    {
        _client?.Dispose();
        if (_app is not null) await _app.DisposeAsync();
    }

    public void Dispose() { }
}
