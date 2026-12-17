using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Eling.Backend.Apiker;
using Eling.Backend.Bootstrap;
using Eling.Core.Apiker;
using Microsoft.AspNetCore.Builder;

namespace Eling.Backend.Tests.Apiker;

// CreateSelfContained sets the process-global ELING_* data/skills dirs, so this
// class must join the serial collection that owns those variables.
[Collection(ElingDataDirCollection.Name)]
public sealed class ApikerManualRequestTests : IAsyncLifetime, IDisposable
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
    }

    private async Task<ApikerModule> CreateModuleAsync(string name)
    {
        var response = await _client!.PostAsJsonAsync("/api/apiker/modules", new ApikerModuleRequest(name), WebJson);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<ApikerModule>(WebJson))!;
    }

    private Task<HttpResponseMessage> CreateRequestAsync(string moduleId, ApikerManualRequest body) =>
        _client!.PostAsJsonAsync($"/api/apiker/modules/{moduleId}/requests", body, WebJson);

    [Fact]
    public async Task Create_StoresAManualRequest_WithTheMethodAndPath()
    {
        var module = await CreateModuleAsync("Manual");

        var response = await CreateRequestAsync(module.Id, new ApikerManualRequest("get", " /v1/ping "));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var request = await response.Content.ReadFromJsonAsync<ApikerRequest>(WebJson);
        Assert.NotNull(request);
        Assert.Equal("manual", request!.Source);
        Assert.Equal("GET /v1/ping", request.Name);
        Assert.Null(request.SpecSourceId);
        Assert.Null(request.Folder);
        var step = Assert.Single(request.Steps);
        Assert.Equal("GET", step.Method);
        Assert.Equal("/v1/ping", step.PathOrUrl);
    }

    [Fact]
    public async Task Create_KeepsTheFolderAndName_AndSuffixesATakenName()
    {
        var module = await CreateModuleAsync("Manual");
        var first = await (await CreateRequestAsync(module.Id, new ApikerManualRequest("POST", "https://api.example.com/x", "create", "a/b")))
            .Content.ReadFromJsonAsync<ApikerRequest>(WebJson);

        var second = await (await CreateRequestAsync(module.Id, new ApikerManualRequest("POST", "https://api.example.com/y", "create")))
            .Content.ReadFromJsonAsync<ApikerRequest>(WebJson);

        Assert.Equal("a/b", first!.Folder);
        Assert.Equal("create", first.Name);
        Assert.Equal("create-2", second!.Name);
        Assert.Null(second.Folder);
    }

    [Theory]
    [InlineData("TRACE", "/v1/ping")]
    [InlineData("", "/v1/ping")]
    [InlineData("GET", "  ")]
    [InlineData("GET", "v1/ping")]
    public async Task Create_RefusesABadMethodOrPath(string method, string path)
    {
        var module = await CreateModuleAsync("Manual");

        var response = await CreateRequestAsync(module.Id, new ApikerManualRequest(method, path));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Create_UnknownModule_Is404()
    {
        var response = await CreateRequestAsync("nope", new ApikerManualRequest("GET", "/x"));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Create_SurvivesASpecReimport_BecauseItIsNotPartOfTheSpec()
    {
        var module = await CreateModuleAsync("Manual");
        await CreateRequestAsync(module.Id, new ApikerManualRequest("GET", "/manual/ping", "hand written"));

        const string spec = """
            {"openapi":"3.0.3","info":{"title":"Spec","version":"1.0"},
             "paths":{"/spec/ping":{"get":{"operationId":"specPing"}}}}
            """;
        using var form = new MultipartFormDataContent();
        form.Add(new StringContent("spec"), "name");
        var file = new ByteArrayContent(Encoding.UTF8.GetBytes(spec));
        file.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        form.Add(file, "file", "openapi.json");
        var import = await _client!.PostAsync($"/api/apiker/modules/{module.Id}/import/openapi", form);
        import.EnsureSuccessStatusCode();

        var detail = await _client.GetFromJsonAsync<JsonElement>($"/api/apiker/modules/{module.Id}", WebJson);
        var names = detail.GetProperty("requests").EnumerateArray()
            .Select(request => request.GetProperty("name").GetString())
            .ToList();
        Assert.Contains("hand written", names);
        Assert.Contains("specPing", names);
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
