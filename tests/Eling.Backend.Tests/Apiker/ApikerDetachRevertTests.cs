using System.Net;
using System.Net.Http;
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
/// Detaching a spec request makes it manual and keeps the source from
/// regenerating its operation; reverting restores the source's definition.
/// </summary>
// CreateSelfContained sets the process-global ELING_* data/skills dirs, so this
// class must join the serial collection that owns those variables.
[Collection(ElingDataDirCollection.Name)]
public sealed class ApikerDetachRevertTests : IAsyncLifetime, IDisposable
{
    private const string Spec = """
        { "openapi": "3.0.3", "paths": {
            "/ping": { "get": { "operationId": "ping", "tags": ["Health"] } },
            "/pong": { "get": { "operationId": "pong", "tags": ["Health"] } } } }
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
            BaseAddress = new Uri($"http://127.0.0.1:{port}"),
        };
    }

    private async Task<ApikerModule> CreateModuleAsync()
    {
        var response = await _client!.PostAsJsonAsync("/api/apiker/modules", new ApikerModuleRequest("Tracked"), WebJson);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<ApikerModule>(WebJson))!;
    }

    private static MultipartFormDataContent SpecForm()
    {
        var form = new MultipartFormDataContent();
        form.Add(new StringContent("tracked-spec"), "name");
        var file = new ByteArrayContent(Encoding.UTF8.GetBytes(Spec));
        file.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json");
        form.Add(file, "file", "openapi.json");
        return form;
    }

    private async Task<JsonElement> ModuleDetailAsync(string moduleId) =>
        await _client!.GetFromJsonAsync<JsonElement>($"/api/apiker/modules/{moduleId}", WebJson);

    private static JsonElement RequestNamed(JsonElement detail, string name) =>
        detail.GetProperty("requests").EnumerateArray().Single(r => r.GetProperty("name").GetString() == name);

    [Fact]
    public async Task Detach_TurnsTheRequestManual_AndTheNextReimportDoesNotRegenerateIt()
    {
        var module = await CreateModuleAsync();
        using var firstImport = SpecForm();
        (await _client!.PostAsync($"/api/apiker/modules/{module.Id}/import/openapi", firstImport)).EnsureSuccessStatusCode();
        var detail = await ModuleDetailAsync(module.Id);
        Assert.Equal(2, detail.GetProperty("requests").GetArrayLength());
        var ping = RequestNamed(detail, "ping");
        var id = ping.GetProperty("id").GetString()!;
        var sourceId = ping.GetProperty("specSourceId").GetString()!;

        var detached = await _client.PostAsync($"/api/apiker/requests/{id}/detach", null);

        detached.EnsureSuccessStatusCode();
        var body = await detached.Content.ReadFromJsonAsync<JsonElement>(WebJson);
        Assert.Equal("manual", body.GetProperty("source").GetString());
        Assert.Equal(JsonValueKind.Null, body.GetProperty("specSourceId").ValueKind);

        // Reimporting the same document must not create a second ping beside it.
        using var reimport = new MultipartFormDataContent();
        var file = new ByteArrayContent(Encoding.UTF8.GetBytes(Spec));
        file.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json");
        reimport.Add(file, "file", "openapi.json");
        (await _client.PutAsync($"/api/apiker/spec-sources/{sourceId}/file", reimport)).EnsureSuccessStatusCode();

        detail = await ModuleDetailAsync(module.Id);
        Assert.Equal(2, detail.GetProperty("requests").GetArrayLength());
        var kept = detail.GetProperty("requests").EnumerateArray().Single(r => r.GetProperty("id").GetString() == id);
        Assert.Equal("manual", kept.GetProperty("source").GetString());
    }

    [Fact]
    public async Task Revert_RestoresTheSourcesDefinition_OverALocalEdit()
    {
        var module = await CreateModuleAsync();
        using var form = SpecForm();
        (await _client!.PostAsync($"/api/apiker/modules/{module.Id}/import/openapi", form)).EnsureSuccessStatusCode();
        var detail = await ModuleDetailAsync(module.Id);
        var ping = RequestNamed(detail, "ping");
        var id = ping.GetProperty("id").GetString()!;

        // A local edit on the stored step, the thing a reimport would overwrite.
        var store = _app!.Services.GetRequiredService<JsonApikerStore>();
        store.Update(current => current with
        {
            Requests = current.Requests
                .Select(r => r.Id == id
                    ? r with { Steps = [r.Steps[0] with { PathOrUrl = "/tampered" }] }
                    : r)
                .ToList(),
        });

        var reverted = await _client.PostAsync($"/api/apiker/requests/{id}/revert", null);

        reverted.EnsureSuccessStatusCode();
        var body = await reverted.Content.ReadFromJsonAsync<JsonElement>(WebJson);
        Assert.Equal("/ping", body.GetProperty("steps")[0].GetProperty("pathOrUrl").GetString());
    }

    [Fact]
    public async Task Revert_ARequestThatIsNoLongerTracked_IsRefused()
    {
        var module = await CreateModuleAsync();
        using var form = SpecForm();
        (await _client!.PostAsync($"/api/apiker/modules/{module.Id}/import/openapi", form)).EnsureSuccessStatusCode();
        var id = RequestNamed(await ModuleDetailAsync(module.Id), "ping").GetProperty("id").GetString()!;
        (await _client.PostAsync($"/api/apiker/requests/{id}/detach", null)).EnsureSuccessStatusCode();

        var refused = await _client.PostAsync($"/api/apiker/requests/{id}/revert", null);

        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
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
