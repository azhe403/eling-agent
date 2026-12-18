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

// CreateSelfContained sets the process-global ELING_* data/skills dirs, so this
// class must join the serial collection that owns those variables.
[Collection(ElingDataDirCollection.Name)]
public sealed class ApikerSourceFileReimportTests : IAsyncLifetime, IDisposable
{
    private const string PingSpec = """
        {"openapi":"3.0.3","info":{"title":"Verify API","version":"1.0.0"},
         "paths":{"/ping":{"get":{"operationId":"verifyPing"}}}}
        """;

    private const string OrdersSpec = """
        {"openapi":"3.0.3","info":{"title":"Orders API","version":"2.0.0"},
         "paths":{"/orders":{"get":{"operationId":"listOrders"}},
                  "/orders/{id}":{"get":{"operationId":"getOrder"}}}}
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

    private async Task<ApikerModule> CreateModuleAsync(string name)
    {
        var response = await _client!.PostAsJsonAsync("/api/apiker/modules", new ApikerModuleRequest(name), WebJson);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<ApikerModule>(WebJson))!;
    }

    private static MultipartFormDataContent FileForm(string json, string fileName)
    {
        var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(Encoding.UTF8.GetBytes(json));
        file.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        form.Add(file, "file", fileName);
        return form;
    }

    private async Task<ApikerSpecSource> ImportFileAsync(string moduleId, string fileName, string json)
    {
        using var form = FileForm(json, fileName);
        form.Add(new StringContent("imported"), "name");
        var response = await _client!.PostAsync($"/api/apiker/modules/{moduleId}/import/openapi", form);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<ApikerSpecSource>(WebJson))!;
    }

    private sealed record ReimportOutcome(
        ApikerSpecSource? Spec,
        int Removed);

    private async Task<ReimportOutcome> ReimportFileAsync(string id, string fileName, string json, bool removeMissing = false)
    {
        using var form = FileForm(json, fileName);
        if (removeMissing) form.Add(new StringContent("true"), "removeMissing");
        var response = await _client!.PutAsync($"/api/apiker/spec-sources/{id}/file", form);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<ReimportOutcome>(WebJson))!;
    }

    [Fact]
    public async Task ReimportFile_ReplacesTheSourceInPlace_KeepingPriorityAndName()
    {
        var module = await CreateModuleAsync("Files");
        var imported = await ImportFileAsync(module.Id, "ping.json", PingSpec);
        var store = _app!.Services.GetRequiredService<JsonApikerStore>();
        store.Update(current => current with
        {
            SpecSources = current.SpecSources
                .Select(s => s.Id == imported.Id ? s with { NameOverride = "Kept name", SortOrder = 7 } : s)
                .ToList(),
        });

        var reimported = (await ReimportFileAsync(imported.Id, "orders.json", OrdersSpec)).Spec!;

        Assert.Equal(imported.Id, reimported.Id);
        Assert.Equal("file", reimported.Kind);
        Assert.Null(reimported.Url);
        Assert.Equal("orders.json", reimported.OriginalFileName);
        Assert.Equal("Kept name", reimported.NameOverride);
        Assert.Equal(7, reimported.SortOrder);
        Assert.Equal("ok", reimported.LastStatus);
        Assert.Null(reimported.LastError);
        Assert.Equal(2, reimported.OperationCount);
        Assert.Single(store.GetSnapshot().SpecSources, source => source.ModuleId == module.Id);
        Assert.Equal(OrdersSpec, await store.ReadPayloadAsync(imported.Id));
    }

    [Fact]
    public async Task ReimportFile_RegeneratesTheRequestsFromTheNewDocument()
    {
        var module = await CreateModuleAsync("Files");
        var imported = await ImportFileAsync(module.Id, "ping.json", PingSpec);

        var outcome = await ReimportFileAsync(imported.Id, "orders.json", OrdersSpec, removeMissing: true);

        Assert.Equal(1, outcome.Removed);
        var detail = await _client!.GetFromJsonAsync<JsonElement>($"/api/apiker/modules/{module.Id}", WebJson);
        var names = detail.GetProperty("requests").EnumerateArray()
            .Select(request => request.GetProperty("name").GetString())
            .ToList();
        Assert.Equal(2, names.Count);
        Assert.Contains("listOrders", names);
        Assert.Contains("getOrder", names);
        Assert.DoesNotContain("verifyPing", names);
    }

    [Fact]
    public async Task ReimportFile_WithoutRemoval_KeepsRequestsThatLeftTheDocument()
    {
        var module = await CreateModuleAsync("Files");
        var imported = await ImportFileAsync(module.Id, "ping.json", PingSpec);

        var outcome = await ReimportFileAsync(imported.Id, "orders.json", OrdersSpec);

        Assert.Equal(0, outcome.Removed);
        var detail = await _client!.GetFromJsonAsync<JsonElement>($"/api/apiker/modules/{module.Id}", WebJson);
        var names = detail.GetProperty("requests").EnumerateArray()
            .Select(request => request.GetProperty("name").GetString())
            .ToList();
        Assert.Equal(3, names.Count);
        Assert.Contains("verifyPing", names);
        Assert.Contains("listOrders", names);
        Assert.Contains("getOrder", names);
    }

    [Fact]
    public async Task ReimportFile_UnknownSource_Is404_AndAMissingFile_Is400()
    {
        using var form = FileForm(PingSpec, "ping.json");
        var unknown = await _client!.PutAsync("/api/apiker/spec-sources/nope/file", form);
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);

        var module = await CreateModuleAsync("Files");
        var imported = await ImportFileAsync(module.Id, "ping.json", PingSpec);
        using var noFileForm = new MultipartFormDataContent { { new StringContent("x"), "note" } };
        var noFile = await _client.PutAsync($"/api/apiker/spec-sources/{imported.Id}/file", noFileForm);
        Assert.Equal(HttpStatusCode.BadRequest, noFile.StatusCode);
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
