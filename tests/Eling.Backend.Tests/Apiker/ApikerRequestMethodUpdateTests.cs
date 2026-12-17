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
using Microsoft.Extensions.DependencyInjection;

namespace Eling.Backend.Tests.Apiker;

/// <summary>
/// The stored path update also carries the method: a manual request may switch
/// GET / POST / ..., while a URL-sourced spec request stays locked.
/// </summary>
// CreateSelfContained sets the process-global ELING_* data/skills dirs, so this
// class must join the serial collection that owns those variables.
[Collection(ElingDataDirCollection.Name)]
public sealed class ApikerRequestMethodUpdateTests : IAsyncLifetime, IDisposable
{
    private const string PingSpec = """
        {"openapi":"3.0.3","info":{"title":"Verify API","version":"1.0.0"},
         "paths":{"/ping":{"get":{"operationId":"verifyPing"}}}}
        """;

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

    private async Task<ApikerModule> CreateModuleWithPingAsync()
    {
        var module = await (await _client!.PostAsJsonAsync("/api/apiker/modules", new ApikerModuleRequest("Methods"), WebJson))
            .Content.ReadFromJsonAsync<ApikerModule>(WebJson);
        using var form = new MultipartFormDataContent();
        form.Add(new StringContent("ping"), "name");
        var file = new ByteArrayContent(Encoding.UTF8.GetBytes(PingSpec));
        file.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        form.Add(file, "file", "openapi.json");
        var import = await _client.PostAsync($"/api/apiker/modules/{module!.Id}/import/openapi", form);
        import.EnsureSuccessStatusCode();
        return module;
    }

    private async Task<string> FirstRequestIdAsync(string moduleId)
    {
        var detail = await _client!.GetFromJsonAsync<JsonElement>($"/api/apiker/modules/{moduleId}", WebJson);
        return detail.GetProperty("requests")[0].GetProperty("id").GetString()!;
    }

    [Fact]
    public async Task UpdatePath_WithMethod_ChangesBoth()
    {
        var module = await CreateModuleWithPingAsync();
        var requestId = await FirstRequestIdAsync(module.Id);

        var response = await _client!.PutAsJsonAsync($"/api/apiker/requests/{requestId}/path",
            new ApikerRequestPathRequest("/v2/ping", "post"), WebJson);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var updated = await response.Content.ReadFromJsonAsync<ApikerRequest>(WebJson);
        Assert.Equal("POST", updated!.Steps[0].Method);
        Assert.Equal("/v2/ping", updated.Steps[0].PathOrUrl);
    }

    [Fact]
    public async Task UpdatePath_WithoutMethod_KeepsTheStoredMethod()
    {
        var module = await CreateModuleWithPingAsync();
        var requestId = await FirstRequestIdAsync(module.Id);

        var updated = await (await _client!.PutAsJsonAsync($"/api/apiker/requests/{requestId}/path",
            new ApikerRequestPathRequest("/v2/ping"), WebJson)).Content.ReadFromJsonAsync<ApikerRequest>(WebJson);

        Assert.Equal("GET", updated!.Steps[0].Method);
        Assert.Equal("/v2/ping", updated.Steps[0].PathOrUrl);
    }

    [Fact]
    public async Task UpdatePath_WithAnUnknownMethod_Is400()
    {
        var module = await CreateModuleWithPingAsync();
        var requestId = await FirstRequestIdAsync(module.Id);

        var response = await _client!.PutAsJsonAsync($"/api/apiker/requests/{requestId}/path",
            new ApikerRequestPathRequest("/v2/ping", "TRACE"), WebJson);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task UpdatePath_UrlSourcedSpecRequest_IsRefused_EvenWithAMethod()
    {
        var module = await CreateModuleWithPingAsync();
        var requestId = await FirstRequestIdAsync(module.Id);
        var store = _app!.Services.GetRequiredService<JsonApikerStore>();
        store.Update(current => current with
        {
            SpecSources = current.SpecSources.Select(s => s with
            {
                Kind = "url",
                Url = "https://specs.example.com/openapi.json",
            }).ToList(),
        });

        var response = await _client!.PutAsJsonAsync($"/api/apiker/requests/{requestId}/path",
            new ApikerRequestPathRequest("/v2/ping", "POST"), WebJson);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task UpdateScratchPath_WithMethod_ChangesBoth()
    {
        var entry = await (await _client!.PostAsJsonAsync("/api/apiker/scratchpad",
            new ApikerScratchRequest("pad-method", "curl https://example.test/x"), WebJson))
            .Content.ReadFromJsonAsync<ApikerScratchEntry>(WebJson);

        var response = await _client.PutAsJsonAsync($"/api/apiker/scratchpad/{entry!.Id}/path",
            new ApikerRequestPathRequest("/v2/x", "delete"), WebJson);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var updated = await response.Content.ReadFromJsonAsync<ApikerScratchEntry>(WebJson);
        Assert.Equal("DELETE", updated!.Steps[0].Method);
        Assert.Equal("/v2/x", updated.Steps[0].PathOrUrl);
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
