using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text.Json;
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
    public async Task ImportOpenApi_File_CreatesSpecAndRequest()
    {
        var module = await CreateModule("SpecModule", null);
        const string json = """
            {
              "openapi": "3.0.3",
              "info": { "title": "Verify API", "version": "1.0.0" },
              "servers": [{ "url": "https://api.example.com/v1" }],
              "paths": {
                "/ping": { "get": { "operationId": "verifyPing", "responses": { "200": { "description": "ok" } } } }
              }
            }
            """;
        using var form = new MultipartFormDataContent();
        form.Add(new StringContent("verify-spec"), "name");
        var file = new ByteArrayContent(System.Text.Encoding.UTF8.GetBytes(json));
        file.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json");
        form.Add(file, "file", "openapi.json");

        var response = await _client!.PostAsync($"/api/apiker/modules/{module.Id}/import/openapi", form);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var spec = await response.Content.ReadFromJsonAsync<ApikerSpecSource>(WebJson);
        Assert.NotNull(spec);
        Assert.Equal(1, spec!.OperationCount);
        var detail = await _client.GetFromJsonAsync<JsonElement>(
            $"/api/apiker/modules/{module.Id}", WebJson);
        var requests = detail.GetProperty("requests");
        Assert.Equal(1, requests.GetArrayLength());
        Assert.Equal("verifyPing", requests[0].GetProperty("name").GetString());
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

    [Theory]
    [InlineData("dev", "DEV")]
    [InlineData("dev", " dev ")]
    [InlineData("dev", "  ")]
    public async Task Environments_DuplicateOrBlankName_ReturnsBadRequest(string first, string second)
    {
        var module = await CreateModule("NamedEnvs", null);
        var envs = new[]
        {
            Env("e1", module.Id, first, isDefault: true),
            Env("e2", module.Id, second, isDefault: false),
        };

        var response = await _client!.PutAsJsonAsync($"/api/apiker/modules/{module.Id}/environments",
            new ApikerEnvironmentsRequest(envs), WebJson);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    private static ApikerEnvironment Env(string id, string moduleId, string name, bool isDefault) => new(
        id, moduleId, name, "https://api.example.com/v1", [], isDefault, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);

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
