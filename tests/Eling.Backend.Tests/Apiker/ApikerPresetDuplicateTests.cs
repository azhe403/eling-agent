using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text.Json;
using Eling.Backend.Apiker;
using Eling.Backend.Bootstrap;
using Eling.Core.Apiker;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;

namespace Eling.Backend.Tests.Apiker;

/// <summary>
/// Duplicating a preset: the whole saved input set is copied under the same
/// request, the default name is unique, and an explicit name must be free.
/// </summary>
// CreateSelfContained sets the process-global ELING_* data/skills dirs, so this
// class must join the serial collection that owns those variables.
[Collection(ElingDataDirCollection.Name)]
public sealed class ApikerPresetDuplicateTests : IAsyncLifetime, IDisposable
{
    private const string Inputs = """
        {"path":{"id":"42"},"query":{"page":"2"},"queryOff":{"hidden":"1"},"extra":"tail","body":"{\"a\":1}"}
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

    private async Task<string> CreateRequestAsync()
    {
        var module = await (await _client!.PostAsJsonAsync("/api/apiker/modules", new ApikerModuleRequest("Presets"), WebJson))
            .Content.ReadFromJsonAsync<ApikerModule>(WebJson);
        var request = await (await _client.PostAsJsonAsync($"/api/apiker/modules/{module!.Id}/requests",
            new ApikerManualRequest("GET", "/ping", "ping"))).Content.ReadFromJsonAsync<ApikerRequest>(WebJson);
        return request!.Id;
    }

    private async Task<ApikerPreset> CreatePresetAsync(string requestId, string name)
    {
        var response = await _client!.PostAsJsonAsync("/api/apiker/presets",
            new ApikerPresetRequest(name, requestId, Inputs), WebJson);
        response.EnsureSuccessStatusCode();
        var list = await response.Content.ReadFromJsonAsync<System.Collections.Generic.List<ApikerPreset>>(WebJson);
        return list!.Single(p => p.Name == name);
    }

    private Task<HttpResponseMessage> DuplicateAsync(string presetId, string? name) =>
        _client!.PostAsJsonAsync($"/api/apiker/presets/{presetId}/duplicate", new ApikerPresetNameRequest(name), WebJson);

    [Fact]
    public async Task Duplicate_CopiesTheWholeInputSet_UnderAUniqueCopyName()
    {
        var requestId = await CreateRequestAsync();
        var source = await CreatePresetAsync(requestId, "orders");

        var first = await (await DuplicateAsync(source.Id, null)).Content.ReadFromJsonAsync<ApikerPreset>(WebJson);
        var second = await (await DuplicateAsync(source.Id, null)).Content.ReadFromJsonAsync<ApikerPreset>(WebJson);

        Assert.NotEqual(source.Id, first!.Id);
        Assert.Equal(requestId, first.RequestId);
        Assert.Equal("orders (copy)", first.Name);
        Assert.Equal("orders (copy 2)", second!.Name);
        using var expected = JsonDocument.Parse(Inputs);
        using var actual = JsonDocument.Parse(first.Inputs);
        Assert.Equal(expected.RootElement.GetProperty("path").GetRawText(),
            actual.RootElement.GetProperty("path").GetRawText());
        Assert.Equal(expected.RootElement.GetProperty("queryOff").GetRawText(),
            actual.RootElement.GetProperty("queryOff").GetRawText());
        Assert.Equal(expected.RootElement.GetProperty("body").GetString(),
            actual.RootElement.GetProperty("body").GetString());
        Assert.Equal(expected.RootElement.GetProperty("extra").GetString(),
            actual.RootElement.GetProperty("extra").GetString());
        Assert.Equal(3, ApikerPresetsStore.All(_app!.Services.GetRequiredService<JsonApikerStore>().StorageDirectory).Count);
    }

    [Fact]
    public async Task Duplicate_UsesAnExplicitFreeName_AndRefusesATakenOne()
    {
        var requestId = await CreateRequestAsync();
        var source = await CreatePresetAsync(requestId, "orders");
        await CreatePresetAsync(requestId, "taken");

        var refused = await DuplicateAsync(source.Id, "taken");
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);

        var named = await (await DuplicateAsync(source.Id, "  second  ")).Content.ReadFromJsonAsync<ApikerPreset>(WebJson);
        Assert.Equal("second", named!.Name);
    }

    [Fact]
    public async Task Duplicate_UnknownPreset_Is404()
    {
        var response = await DuplicateAsync("preset-nope", null);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Duplicate_WhenTheOwningRequestIsGone_Is400()
    {
        var requestId = await CreateRequestAsync();
        var source = await CreatePresetAsync(requestId, "orders");
        var store = _app!.Services.GetRequiredService<JsonApikerStore>();
        store.Update(current => current with
        {
            Requests = current.Requests.Where(r => r.Id != requestId).ToList(),
        });

        var response = await DuplicateAsync(source.Id, null);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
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
