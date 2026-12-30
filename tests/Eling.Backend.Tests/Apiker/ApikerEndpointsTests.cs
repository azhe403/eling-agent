using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text.Json;
using Eling.Backend.Apiker;
using Eling.Backend.Bootstrap;
using Eling.Core.Apiker;
using Microsoft.AspNetCore.Builder;

namespace Eling.Backend.Tests.Apiker;

// CreateSelfContained sets the process-global ELING_* data/skills dirs, so this
// class must join the serial collection that owns those variables.
[Collection(ElingDataDirCollection.Name)]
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
    public async Task Inputs_RoundTripOnTheServer_AndRejectANonObject()
    {
        var empty = await _client!.GetFromJsonAsync<ApikerInputsRequest>("/api/apiker/inputs", WebJson);
        Assert.Equal("{}", empty!.Inputs);

        var blob = "{\"req-1\":{\"path\":{\"a\":\"1\"}}}";
        var saved = await _client.PutAsJsonAsync("/api/apiker/inputs", new ApikerInputsRequest(blob), WebJson);
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);

        var read = await _client.GetFromJsonAsync<ApikerInputsRequest>("/api/apiker/inputs", WebJson);
        using (var expected = JsonDocument.Parse(blob))
        using (var actual = JsonDocument.Parse(read!.Inputs))
            Assert.Equal(expected.RootElement.GetRawText(), JsonSerializer.Serialize(actual.RootElement));
        Assert.Contains("\n", read.Inputs);

        var rejected = await _client.PutAsJsonAsync("/api/apiker/inputs", new ApikerInputsRequest("[1]"), WebJson);
        Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
    }

    [Fact]
    public async Task ScratchFolders_CreateNested_MoveEntryInAndOut()
    {
        var created = await _client!.PostAsJsonAsync("/api/apiker/scratchpad/folders", new ApikerScratchFolderRequest("a/ b /c"), WebJson);
        Assert.Equal(HttpStatusCode.OK, created.StatusCode);
        var folders = await _client.GetFromJsonAsync<List<string>>("/api/apiker/scratchpad/folders", WebJson);
        Assert.Equal(["a", "a/b", "a/b/c"], folders);

        var blank = await _client.PostAsJsonAsync("/api/apiker/scratchpad/folders", new ApikerScratchFolderRequest(" / "), WebJson);
        Assert.Equal(HttpStatusCode.BadRequest, blank.StatusCode);

        var entry = await (await _client.PostAsJsonAsync("/api/apiker/scratchpad",
            new ApikerScratchRequest("one", "curl https://example.test/x"), WebJson)).Content.ReadFromJsonAsync<ApikerScratchEntry>(WebJson);
        var moved = await _client.PutAsJsonAsync($"/api/apiker/scratchpad/{entry!.Id}/folder", new ApikerScratchFolderRequest("a/b"), WebJson);
        Assert.Equal(HttpStatusCode.OK, moved.StatusCode);
        var inside = await _client.GetFromJsonAsync<ApikerScratchEntry>($"/api/apiker/scratchpad/{entry.Id}", WebJson);
        Assert.Equal("a/b", inside!.Folder);

        await _client.PutAsJsonAsync($"/api/apiker/scratchpad/{entry.Id}/folder", new ApikerScratchFolderRequest(null), WebJson);
        var root = await _client.GetFromJsonAsync<ApikerScratchEntry>($"/api/apiker/scratchpad/{entry.Id}", WebJson);
        Assert.Null(root!.Folder);

        var missing = await _client.PutAsJsonAsync("/api/apiker/scratchpad/nope/folder", new ApikerScratchFolderRequest("a"), WebJson);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
    }

    [Fact]
    public async Task Presets_SaveApplyDelete_AndDuplicateDoesNotTouchTheOriginal()
    {
        var blob = "{\"path\":{},\"query\":{},\"queryOff\":{},\"extra\":\"\",\"body\":\"{}\"}";
        var saved = await (await _client!.PostAsJsonAsync("/api/apiker/presets",
            new ApikerPresetRequest("full", "scratch-x", blob), WebJson)).Content.ReadFromJsonAsync<List<ApikerPreset>>(WebJson);
        var preset = Assert.Single(saved!);
        Assert.Equal("scratch-x", preset.RequestId);

        var listed = await _client.GetFromJsonAsync<List<ApikerPreset>>("/api/apiker/presets?requestId=scratch-x", WebJson);
        Assert.Equal(preset.Id, Assert.Single(listed!).Id);

        var other = await _client.GetFromJsonAsync<List<ApikerPreset>>("/api/apiker/presets?requestId=nope", WebJson);
        Assert.Empty(other!);

        var bad = await _client.PostAsJsonAsync("/api/apiker/presets", new ApikerPresetRequest("x", "scratch-x", "[1]"), WebJson);
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);

        var renamed = await _client.PutAsJsonAsync($"/api/apiker/presets/{preset.Id}", new ApikerPresetRequest("renamed"), WebJson);
        Assert.Equal("renamed", (await renamed.Content.ReadFromJsonAsync<ApikerPreset>(WebJson))!.Name);

        var gone = await _client.DeleteAsync($"/api/apiker/presets/{preset.Id}");
        Assert.Equal(HttpStatusCode.OK, gone.StatusCode);
        Assert.Empty(await _client.GetFromJsonAsync<List<ApikerPreset>>("/api/apiker/presets?requestId=scratch-x", WebJson) ?? []);
    }

    [Fact]
    public async Task PresetUpdate_WithAStaleVersion_Answers409_AndTheCurrentOneWins()
    {
        var blob = "{\"body\":\"one\"}";
        var saved = await (await _client!.PostAsJsonAsync("/api/apiker/presets",
            new ApikerPresetRequest("v", "scratch-x", blob), WebJson)).Content.ReadFromJsonAsync<List<ApikerPreset>>(WebJson);
        var preset = Assert.Single(saved!);

        // The version the dashboard read is still current: the write lands.
        var accepted = await _client.PutAsJsonAsync($"/api/apiker/presets/{preset.Id}",
            new ApikerPresetRequest(Inputs: "{\"body\":\"dash\"}", ExpectedUpdatedAt: preset.UpdatedAt), WebJson);
        Assert.Equal(HttpStatusCode.OK, accepted.StatusCode);
        var current = (await accepted.Content.ReadFromJsonAsync<ApikerPreset>(WebJson))!;

        // The same now-stale version is refused instead of overwriting the newer copy.
        var refused = await _client.PutAsJsonAsync($"/api/apiker/presets/{preset.Id}",
            new ApikerPresetRequest(Inputs: "{\"body\":\"late\"}", ExpectedUpdatedAt: preset.UpdatedAt), WebJson);
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);

        var after = Assert.Single((await _client.GetFromJsonAsync<List<ApikerPreset>>("/api/apiker/presets", WebJson))!
            .Where(p => p.Id == preset.Id));
        Assert.Equal("{\"body\":\"dash\"}", after.Inputs);
        Assert.Equal(current.UpdatedAt, after.UpdatedAt);
    }

    [Fact]
    public async Task DuplicateScratch_CopiesWithNewIdAndName()
    {
        var created = await (await _client!.PostAsJsonAsync("/api/apiker/scratchpad",
            new ApikerScratchRequest("one", "curl https://example.test/x"), WebJson)).Content.ReadFromJsonAsync<ApikerScratchEntry>(WebJson);
        var copy = await (await _client.PostAsync($"/api/apiker/scratchpad/{created!.Id}/duplicate", null)).Content.ReadFromJsonAsync<ApikerScratchEntry>(WebJson);
        Assert.NotEqual(created.Id, copy!.Id);
        Assert.Equal("one copy", copy.Name);

        var all = await _client.GetFromJsonAsync<List<ApikerScratchEntry>>("/api/apiker/scratchpad", WebJson);
        Assert.Equal(2, all!.Count);

        var missing = await _client.PostAsync("/api/apiker/scratchpad/nope/duplicate", null);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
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
    public async Task GetTree_SortAndOrderParams_StillListsModulesAZ()
    {
        await CreateModule("beta", null);
        await CreateModule("Alpha", null);

        var tree = await _client!.GetFromJsonAsync<List<ApikerModuleNode>>("/api/apiker/tree?sort=name&order=desc", WebJson);

        Assert.Equal(["Alpha", "beta"], tree!.Select(n => n.Name));
    }

    [Fact]
    public async Task ModuleDetail_FoldersAZ_AndRequestsKeepTheirOrderInsideAFolder()
    {
        var module = await CreateModule("FolderOrder", null);
        var requests = new[]
        {
            new { Name = "Root", Folder = (string?)null },
            new { Name = "One", Folder = (string?)"zeta/inner" },
            new { Name = "Two", Folder = (string?)"beta" },
            new { Name = "Three", Folder = (string?)"Alpha" },
            new { Name = "Zed", Folder = (string?)"Alpha" },
            new { Name = "Able", Folder = (string?)"Alpha" },
            new { Name = "Four", Folder = (string?)"zeta/Apple" },
        };
        foreach (var request in requests)
        {
            var created = await _client!.PostAsJsonAsync($"/api/apiker/modules/{module.Id}/requests",
                new ApikerManualRequest("GET", $"/{request.Name.ToLowerInvariant()}", request.Name, request.Folder), WebJson);
            created.EnsureSuccessStatusCode();
        }

        var detail = await _client!.GetFromJsonAsync<JsonElement>($"/api/apiker/modules/{module.Id}", WebJson);
        var names = detail.GetProperty("requests").EnumerateArray().Select(r => r.GetProperty("name").GetString()).ToList();

        Assert.Equal(["Root", "Three", "Zed", "Able", "Two", "Four", "One"], names);
    }

    [Fact]
    public async Task ScratchFolders_ListAZSegmentBySegment()
    {
        foreach (var folder in new[] { "zeta/inner", "beta", "Alpha/two", "alpha-x", "zeta/Apple" })
        {
            (await _client!.PostAsJsonAsync("/api/apiker/scratchpad/folders", new ApikerScratchFolderRequest(folder), WebJson))
                .EnsureSuccessStatusCode();
        }

        var folders = await _client!.GetFromJsonAsync<List<string>>("/api/apiker/scratchpad/folders", WebJson);

        Assert.Equal(["Alpha", "Alpha/two", "alpha-x", "beta", "zeta", "zeta/Apple", "zeta/inner"], folders);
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
    public async Task ImportOpenApi_Swagger20_SeedsEnvironmentFromHost()
    {
        var module = await CreateModule("LegacyModule", null);
        const string json = """
            {
              "swagger": "2.0",
              "info": { "title": "Legacy", "version": "1.0" },
              "host": "api.example.com",
              "basePath": "/v1",
              "schemes": ["https"],
              "paths": { "/ping": { "get": { "operationId": "legacyPing" } } }
            }
            """;
        using var form = new MultipartFormDataContent();
        form.Add(new StringContent("legacy-spec"), "name");
        var file = new ByteArrayContent(System.Text.Encoding.UTF8.GetBytes(json));
        file.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json");
        form.Add(file, "file", "swagger.json");

        var response = await _client!.PostAsync($"/api/apiker/modules/{module.Id}/import/openapi", form);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var envs = await _client.GetFromJsonAsync<List<ApikerEnvironment>>($"/api/apiker/modules/{module.Id}/environments", WebJson);
        var env = Assert.Single(envs!);
        Assert.Equal("https://api.example.com/v1", env.BaseUrl);
        Assert.True(env.IsDefault);
    }

    [Fact]
    public async Task ImportOpenApi_Swagger20WithoutHost_SeedsNoEnvironment()
    {
        var module = await CreateModule("LegacyNoHost", null);
        const string json = """{ "swagger": "2.0", "paths": { "/ping": { "get": { "operationId": "ping" } } } }""";
        using var form = new MultipartFormDataContent();
        form.Add(new StringContent("no-host-spec"), "name");
        var file = new ByteArrayContent(System.Text.Encoding.UTF8.GetBytes(json));
        file.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json");
        form.Add(file, "file", "swagger.json");

        var response = await _client!.PostAsync($"/api/apiker/modules/{module.Id}/import/openapi", form);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var envs = await _client.GetFromJsonAsync<List<ApikerEnvironment>>($"/api/apiker/modules/{module.Id}/environments", WebJson);
        Assert.Empty(envs!);
    }

    [Fact]
    public async Task ImportPostman_File_CreatesSpecAndRequests()
    {
        var module = await CreateModule("PostmanModule", null);
        const string json = """
            {
              "info": { "name": "Upload Files", "schema": "https://schema.getpostman.com/json/collection/v2.1.0/collection.json" },
              "item": [
                { "name": "Files", "item": [
                  { "name": "Upload", "request": { "method": "POST", "url": "http://localhost:3010/upload",
                      "body": { "mode": "raw", "raw": "{\"a\":1}" } } }
                ] }
              ]
            }
            """;
        using var form = new MultipartFormDataContent();
        form.Add(new StringContent("postman-spec"), "name");
        var file = new ByteArrayContent(System.Text.Encoding.UTF8.GetBytes(json));
        file.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json");
        form.Add(file, "file", "collection.json");

        var response = await _client!.PostAsync($"/api/apiker/modules/{module.Id}/import/openapi", form);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var spec = await response.Content.ReadFromJsonAsync<ApikerSpecSource>(WebJson);
        Assert.Equal(1, spec!.OperationCount);
        var detail = await _client.GetFromJsonAsync<JsonElement>($"/api/apiker/modules/{module.Id}", WebJson);
        var requests = detail.GetProperty("requests");
        Assert.Equal(1, requests.GetArrayLength());
        Assert.Equal("Upload", requests[0].GetProperty("name").GetString());
        Assert.Equal("Files", requests[0].GetProperty("folder").GetString());
    }

    [Fact]
    public async Task DeleteRequest_RemovesItAndItsPresets()
    {
        var module = await CreateModule("DeleteModule", null);
        const string json = """
            { "openapi": "3.0.3", "paths": { "/ping": { "get": { "operationId": "ping" } } } }
            """;
        using var form = new MultipartFormDataContent();
        form.Add(new StringContent("delete-spec"), "name");
        var file = new ByteArrayContent(System.Text.Encoding.UTF8.GetBytes(json));
        file.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json");
        form.Add(file, "file", "openapi.json");
        var import = await _client!.PostAsync($"/api/apiker/modules/{module.Id}/import/openapi", form);
        import.EnsureSuccessStatusCode();
        var detail = await _client.GetFromJsonAsync<JsonElement>($"/api/apiker/modules/{module.Id}", WebJson);
        var requestId = detail.GetProperty("requests")[0].GetProperty("id").GetString()!;
        (await _client.PostAsJsonAsync("/api/apiker/presets",
            new ApikerPresetRequest("prod", requestId, "{}"), WebJson)).EnsureSuccessStatusCode();

        var response = await _client.DeleteAsync($"/api/apiker/requests/{requestId}");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        detail = await _client.GetFromJsonAsync<JsonElement>($"/api/apiker/modules/{module.Id}", WebJson);
        Assert.Equal(0, detail.GetProperty("requests").GetArrayLength());
        var presets = await _client.GetFromJsonAsync<List<ApikerPreset>>("/api/apiker/presets", WebJson);
        Assert.Empty(presets!);
    }

    [Fact]
    public async Task DeleteScratchEntry_RemovesItsPresets()
    {
        var entry = await (await _client!.PostAsJsonAsync("/api/apiker/scratchpad",
            new ApikerScratchRequest("pad-one", "curl https://example.test/x"), WebJson)).Content.ReadFromJsonAsync<ApikerScratchEntry>(WebJson);
        (await _client.PostAsJsonAsync("/api/apiker/presets",
            new ApikerPresetRequest("prod", entry!.Id, "{}"), WebJson)).EnsureSuccessStatusCode();

        var response = await _client.DeleteAsync($"/api/apiker/scratchpad/{entry.Id}");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var presets = await _client.GetFromJsonAsync<List<ApikerPreset>>("/api/apiker/presets", WebJson);
        Assert.Empty(presets!);
    }

    [Fact]
    public async Task UpdatePath_FileSpecRequest_PersistsAndKeepsPresets()
    {
        var module = await CreateModule("EditableFile", null);
        var requestId = await ImportPingFromFile(module.Id);
        (await _client!.PostAsJsonAsync("/api/apiker/presets",
            new ApikerPresetRequest("prod", requestId, "{}"), WebJson)).EnsureSuccessStatusCode();

        var response = await _client.PutAsJsonAsync($"/api/apiker/requests/{requestId}/path",
            new ApikerRequestPathRequest("/v2/ping"), WebJson);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var updated = await response.Content.ReadFromJsonAsync<ApikerRequest>(WebJson);
        Assert.Equal(requestId, updated!.Id);
        Assert.Equal("/v2/ping", updated.Steps[0].PathOrUrl);
        var detail = await _client.GetFromJsonAsync<JsonElement>($"/api/apiker/modules/{module.Id}", WebJson);
        Assert.Equal("/v2/ping", detail.GetProperty("requests")[0].GetProperty("steps")[0].GetProperty("pathOrUrl").GetString());
        var presets = await _client.GetFromJsonAsync<List<ApikerPreset>>("/api/apiker/presets", WebJson);
        Assert.Single(presets!);
    }

    [Fact]
    public async Task UpdatePath_UrlSpecRequest_IsRefused()
    {
        var module = await CreateModule("EditableUrl", null);
        var requestId = await ImportPingFromFile(module.Id);
        // Turn the file binding into a URL binding: a scheduled refresh would
        // silently overwrite a hand edit, so the path stays locked.
        var store = Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions
            .GetRequiredService<JsonApikerStore>(_app!.Services);
        store.Update(current => current with
        {
            SpecSources = current.SpecSources.Select(s => s with
            {
                Kind = "url",
                Url = "https://specs.example.com/openapi.json",
            }).ToList(),
        });

        var response = await _client!.PutAsJsonAsync($"/api/apiker/requests/{requestId}/path",
            new ApikerRequestPathRequest("/v2/ping"), WebJson);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task UpdatePath_CopyRequest_Succeeds_BlankAndUnknownRefused()
    {
        var module = await CreateModule("EditableCopy", null);
        var requestId = await ImportPingFromFile(module.Id);
        var duplicate = await _client!.PostAsync($"/api/apiker/requests/{requestId}/duplicate", null);
        duplicate.EnsureSuccessStatusCode();
        var copy = await duplicate.Content.ReadFromJsonAsync<ApikerRequest>(WebJson);

        var blank = await _client.PutAsJsonAsync($"/api/apiker/requests/{copy!.Id}/path",
            new ApikerRequestPathRequest("  "), WebJson);
        Assert.Equal(HttpStatusCode.BadRequest, blank.StatusCode);

        var edited = await _client.PutAsJsonAsync($"/api/apiker/requests/{copy.Id}/path",
            new ApikerRequestPathRequest("/copy/ping"), WebJson);
        Assert.Equal(HttpStatusCode.OK, edited.StatusCode);

        var missing = await _client.PutAsJsonAsync("/api/apiker/requests/nope/path",
            new ApikerRequestPathRequest("/x"), WebJson);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
    }

    [Fact]
    public async Task RenameRequest_Trims_AndSuffixesATakenName()
    {
        var module = await CreateModule("RenameModule", null);
        var first = await ImportPingFromFile(module.Id);
        var duplicated = await _client!.PostAsync($"/api/apiker/requests/{first}/duplicate", null);
        var second = (await duplicated.Content.ReadFromJsonAsync<ApikerRequest>(WebJson))!.Id;

        var renamed = await _client.PutAsJsonAsync($"/api/apiker/requests/{first}/name",
            new ApikerRequestNameRequest("  username=tester  "), WebJson);
        Assert.Equal(HttpStatusCode.OK, renamed.StatusCode);
        var updated = await renamed.Content.ReadFromJsonAsync<ApikerRequest>(WebJson);
        Assert.Equal("username=tester", updated!.Name);

        // The importer's suffix pattern: a name taken by the same method gets -2.
        var taken = await _client.PutAsJsonAsync($"/api/apiker/requests/{second}/name",
            new ApikerRequestNameRequest("username=tester"), WebJson);
        Assert.Equal(HttpStatusCode.OK, taken.StatusCode);
        Assert.Equal("username=tester-2",
            (await taken.Content.ReadFromJsonAsync<ApikerRequest>(WebJson))!.Name);

        // Another method may take the same name: the method badge tells them apart.
        var switched = await _client.PutAsJsonAsync($"/api/apiker/requests/{second}/path",
            new ApikerRequestPathRequest("/copy/ping", "POST"), WebJson);
        Assert.Equal(HttpStatusCode.OK, switched.StatusCode);
        var shared = await _client.PutAsJsonAsync($"/api/apiker/requests/{second}/name",
            new ApikerRequestNameRequest("username=tester"), WebJson);
        Assert.Equal(HttpStatusCode.OK, shared.StatusCode);
        Assert.Equal("username=tester",
            (await shared.Content.ReadFromJsonAsync<ApikerRequest>(WebJson))!.Name);

        var blank = await _client.PutAsJsonAsync($"/api/apiker/requests/{first}/name",
            new ApikerRequestNameRequest("   "), WebJson);
        Assert.Equal(HttpStatusCode.BadRequest, blank.StatusCode);

        var missing = await _client.PutAsJsonAsync("/api/apiker/requests/nope/name",
            new ApikerRequestNameRequest("x"), WebJson);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
    }

    [Fact]
    public async Task UpdateScratchPath_Persists()
    {
        var entry = await (await _client!.PostAsJsonAsync("/api/apiker/scratchpad",
            new ApikerScratchRequest("pad-path", "curl https://example.test/old"), WebJson)).Content.ReadFromJsonAsync<ApikerScratchEntry>(WebJson);

        var response = await _client.PutAsJsonAsync($"/api/apiker/scratchpad/{entry!.Id}/path",
            new ApikerRequestPathRequest("/new"), WebJson);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var read = await _client.GetFromJsonAsync<ApikerScratchEntry>($"/api/apiker/scratchpad/{entry.Id}", WebJson);
        Assert.Equal("/new", read!.Steps[0].PathOrUrl);

        var missing = await _client.PutAsJsonAsync("/api/apiker/scratchpad/nope/path",
            new ApikerRequestPathRequest("/x"), WebJson);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
    }

    [Fact]
    public async Task RunCurl_ReturnsTheResolvedRequest()
    {
        var entry = await (await _client!.PostAsJsonAsync("/api/apiker/scratchpad",
            new ApikerScratchRequest("pad-curl", "curl https://example.test/x -H 'Authorization: Bearer SECRET' -H 'Accept: application/json'"), WebJson))
            .Content.ReadFromJsonAsync<ApikerScratchEntry>(WebJson);

        var response = await _client.PostAsJsonAsync("/api/apiker/run/curl",
            new ApikerRunRequest(RequestId: entry!.Id), WebJson);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var preview = await response.Content.ReadFromJsonAsync<ApikerCurlPreview>(WebJson);
        Assert.Contains("https://example.test/x", preview!.Curl);
        Assert.Contains("Authorization: Bearer SECRET", preview.Curl);
        Assert.Contains("Accept: application/json", preview.Curl);

        var missing = await _client.PostAsJsonAsync("/api/apiker/run/curl",
            new ApikerRunRequest(RequestId: "nope"), WebJson);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
    }

    [Fact]
    public async Task RunCurl_FormFields_OverrideTheStoredBody()
    {
        var entry = await (await _client!.PostAsJsonAsync("/api/apiker/scratchpad",
            new ApikerScratchRequest("pad-form", "curl -d a=1 https://example.test/x"), WebJson))
            .Content.ReadFromJsonAsync<ApikerScratchEntry>(WebJson);

        var response = await _client.PostAsJsonAsync("/api/apiker/run/curl",
            new ApikerRunRequest(RequestId: entry!.Id,
                BodyType: ApikerBodyType.Multipart,
                FormFields: [new ApikerFormField("title", "hello"), new ApikerFormField("upload", "C:/tmp/a.txt", IsFile: true)]),
            WebJson);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var preview = await response.Content.ReadFromJsonAsync<ApikerCurlPreview>(WebJson);
        Assert.Contains("-F 'title=hello'", preview!.Curl);
        Assert.Contains("-F 'upload=@C:/tmp/a.txt'", preview.Curl);
        Assert.DoesNotContain("--data-raw", preview.Curl);
    }

    [Fact]
    public async Task SpecSources_Reorder_Delete_AndResolveWithoutAUrl()
    {
        var module = await CreateModule("OrderModule", null);
        await ImportPingFromFile(module.Id);
        await ImportPingFromFile(module.Id);
        var detail = await _client!.GetFromJsonAsync<JsonElement>($"/api/apiker/modules/{module.Id}", WebJson);
        var ids = detail.GetProperty("specSources").EnumerateArray()
            .Select(s => s.GetProperty("id").GetString()!).ToList();
        Assert.Equal(2, ids.Count);

        var reversed = ids.AsEnumerable().Reverse().ToList();
        var reorder = await _client.PutAsJsonAsync($"/api/apiker/modules/{module.Id}/spec-sources/order",
            new ApikerSourceOrderRequest(reversed), WebJson);
        Assert.Equal(HttpStatusCode.OK, reorder.StatusCode);
        detail = await _client.GetFromJsonAsync<JsonElement>($"/api/apiker/modules/{module.Id}", WebJson);
        Assert.Equal(reversed, detail.GetProperty("specSources").EnumerateArray()
            .Select(s => s.GetProperty("id").GetString()!).ToList());

        var bad = await _client.PutAsJsonAsync($"/api/apiker/modules/{module.Id}/spec-sources/order",
            new ApikerSourceOrderRequest([ids[0]]), WebJson);
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);

        var deleted = await _client.DeleteAsync($"/api/apiker/spec-sources/{reversed[0]}");
        Assert.Equal(HttpStatusCode.OK, deleted.StatusCode);
        var again = await _client.DeleteAsync($"/api/apiker/spec-sources/{reversed[0]}");
        Assert.Equal(HttpStatusCode.NotFound, again.StatusCode);

        // Only a file source is left: nothing can be fetched, and it is marked skipped.
        var resolve = await _client.PostAsync($"/api/apiker/modules/{module.Id}/spec-sources/resolve", null);
        Assert.Equal(HttpStatusCode.OK, resolve.StatusCode);
        var body = await resolve.Content.ReadFromJsonAsync<JsonElement>(WebJson);
        Assert.Equal(JsonValueKind.Null, body.GetProperty("used").ValueKind);
        Assert.Equal("skipped", body.GetProperty("sources")[0].GetProperty("lastStatus").GetString());
    }

    [Fact]
    public async Task SpecSourceUrl_EditsAUrlSource_AndValidates()
    {
        var module = await CreateModule("UrlEdit", null);
        await ImportPingFromFile(module.Id);
        var detail = await _client!.GetFromJsonAsync<JsonElement>($"/api/apiker/modules/{module.Id}", WebJson);
        var specId = detail.GetProperty("specSources")[0].GetProperty("id").GetString()!;

        // A file source has no URL to edit.
        var fileEdit = await _client.PutAsJsonAsync($"/api/apiker/spec-sources/{specId}/url",
            new ApikerSourceUrlRequest("https://new.example.com/openapi.json"), WebJson);
        Assert.Equal(HttpStatusCode.BadRequest, fileEdit.StatusCode);

        var store = Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions
            .GetRequiredService<JsonApikerStore>(_app!.Services);
        store.Update(current => current with
        {
            SpecSources = current.SpecSources.Select(s => s with
            {
                Kind = "url",
                Url = "https://old.example.com/openapi.json",
            }).ToList(),
        });

        var response = await _client.PutAsJsonAsync($"/api/apiker/spec-sources/{specId}/url",
            new ApikerSourceUrlRequest("https://new.example.com/openapi.json"), WebJson);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var updated = await response.Content.ReadFromJsonAsync<ApikerSpecSource>(WebJson);
        Assert.Equal("https://new.example.com/openapi.json", updated!.Url);

        var invalid = await _client.PutAsJsonAsync($"/api/apiker/spec-sources/{specId}/url",
            new ApikerSourceUrlRequest("not a url"), WebJson);
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);

        var missing = await _client.PutAsJsonAsync("/api/apiker/spec-sources/nope/url",
            new ApikerSourceUrlRequest("https://x.test/a"), WebJson);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
    }

    [Fact]
    public async Task SpecSourceName_OverridesAndClears()
    {
        var module = await CreateModule("NameEdit", null);
        await ImportPingFromFile(module.Id);
        var detail = await _client!.GetFromJsonAsync<JsonElement>($"/api/apiker/modules/{module.Id}", WebJson);
        var specId = detail.GetProperty("specSources")[0].GetProperty("id").GetString()!;

        var set = await _client.PutAsJsonAsync($"/api/apiker/spec-sources/{specId}/name",
            new ApikerSourceNameRequest("  Ping API  "), WebJson);
        Assert.Equal(HttpStatusCode.OK, set.StatusCode);
        var updated = await set.Content.ReadFromJsonAsync<ApikerSpecSource>(WebJson);
        Assert.Equal("Ping API", updated!.NameOverride);

        // A blank name clears the override, so the generated name applies again.
        var cleared = await _client.PutAsJsonAsync($"/api/apiker/spec-sources/{specId}/name",
            new ApikerSourceNameRequest("  "), WebJson);
        Assert.Equal(HttpStatusCode.OK, cleared.StatusCode);
        var back = await cleared.Content.ReadFromJsonAsync<ApikerSpecSource>(WebJson);
        Assert.Null(back!.NameOverride);

        var missing = await _client.PutAsJsonAsync("/api/apiker/spec-sources/nope/name",
            new ApikerSourceNameRequest("x"), WebJson);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
    }

    [Fact]
    public async Task ModuleHeaders_ReportsAppliedAndSkippedForTheEnvironment()
    {
        var module = await CreateModule("HeaderCond", null);
        var now = DateTimeOffset.UtcNow;
        (await _client!.PutAsJsonAsync($"/api/apiker/modules/{module.Id}/environments",
            new ApikerEnvironmentsRequest([
                new ApikerEnvironment("env-1", module.Id, "Staging", "https://api.example.com",
                    [new ApikerHeader("X-Env-Only-Dev", "4", true, [new ApikerEnvironmentMatch("Dev")])], true, now, now),
            ]), WebJson)).EnsureSuccessStatusCode();
        await UpdateModule(module.Id, new ApikerModuleRequest(module.Name, null, null,
            [new ApikerHeader("X-Always", "1"), new ApikerHeader("X-Only-Staging", "2", true, [new ApikerEnvironmentMatch("Staging")])]));

        var staging = await _client.GetFromJsonAsync<JsonElement>(
            $"/api/apiker/modules/{module.Id}/headers?env=Staging", WebJson);

        Assert.Equal("Staging", staging.GetProperty("environment").GetString());
        var applied = staging.GetProperty("applied").EnumerateArray()
            .Select(e => e.GetProperty("header").GetProperty("name").GetString()).ToList();
        var skipped = staging.GetProperty("skipped").EnumerateArray()
            .Select(e => e.GetProperty("header").GetProperty("name").GetString()).ToList();
        Assert.Contains("X-Always", applied);
        Assert.Contains("X-Only-Staging", applied);
        Assert.Contains("X-Env-Only-Dev", skipped);
    }

    [Fact]
    public async Task ImportCurl_KeepsFormFieldsForModuleAndScratchpad()
    {
        var module = await CreateModule("FormCurl", null);
        var response = await _client!.PostAsJsonAsync($"/api/apiker/modules/{module.Id}/requests/curl",
            new ApikerScratchRequest("form", "curl -X POST https://x/api -F 'name=value' -F 'file=@path.txt'"), WebJson);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var created = await response.Content.ReadFromJsonAsync<ApikerRequest>(WebJson);
        Assert.Equal(ApikerBodyType.Multipart, created!.Steps[0].BodyType);
        Assert.Equal(
            [new ApikerFormField("name", "value"), new ApikerFormField("file", "path.txt", IsFile: true)],
            created.Steps[0].FormFields);

        // The fields survive the store: the module detail reads them back.
        var detail = await _client.GetFromJsonAsync<JsonElement>($"/api/apiker/modules/{module.Id}", WebJson);
        var step = detail.GetProperty("requests")[0].GetProperty("steps")[0];
        Assert.Equal("multipart", step.GetProperty("bodyType").GetString());
        Assert.Equal("file", step.GetProperty("formFields")[1].GetProperty("name").GetString());

        var scratch = await _client.PostAsJsonAsync("/api/apiker/scratchpad",
            new ApikerScratchRequest("form-pad", "curl -X POST https://x/api -d 'a=1&b=2'"), WebJson);
        Assert.Equal(HttpStatusCode.OK, scratch.StatusCode);
        var entry = await scratch.Content.ReadFromJsonAsync<ApikerScratchEntry>(WebJson);
        Assert.Equal(ApikerBodyType.UrlEncoded, entry!.Steps[0].BodyType);
        Assert.Equal("a=1&b=2", entry.Steps[0].Body);
    }

    [Fact]
    public async Task ImportCurlIntoModule_CreatesAManualRequest()
    {
        var module = await CreateModule("CurlModule", null);
        var response = await _client!.PostAsJsonAsync($"/api/apiker/modules/{module.Id}/requests/curl",
            new ApikerScratchRequest("lint", "curl https://example.test/x -H 'Accept: application/json'"), WebJson);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var created = await response.Content.ReadFromJsonAsync<ApikerRequest>(WebJson);
        Assert.Equal("manual", created!.Source);
        Assert.Null(created.SpecSourceId);
        Assert.Equal("lint", created.Name);
        var detail = await _client.GetFromJsonAsync<JsonElement>($"/api/apiker/modules/{module.Id}", WebJson);
        Assert.Equal(1, detail.GetProperty("requests").GetArrayLength());

        // A repeated name gets a suffix instead of a clash.
        var again = await _client.PostAsJsonAsync($"/api/apiker/modules/{module.Id}/requests/curl",
            new ApikerScratchRequest("lint", "curl https://example.test/y"), WebJson);
        var second = await again.Content.ReadFromJsonAsync<ApikerRequest>(WebJson);
        Assert.Equal("lint-2", second!.Name);

        var bad = await _client.PostAsJsonAsync($"/api/apiker/modules/{module.Id}/requests/curl",
            new ApikerScratchRequest("x", "wget https://x"), WebJson);
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);

        var missing = await _client.PostAsJsonAsync("/api/apiker/modules/nope/requests/curl",
            new ApikerScratchRequest("x", "curl https://x"), WebJson);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
    }

    [Fact]
    public async Task ImportCurlIntoModule_KeepsTheFolder()
    {
        var module = await CreateModule("CurlFolder", null);
        var response = await _client!.PostAsJsonAsync($"/api/apiker/modules/{module.Id}/requests/curl",
            new ApikerScratchRequest("nested", "curl https://example.test/x", "a/b"), WebJson);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var created = await response.Content.ReadFromJsonAsync<ApikerRequest>(WebJson);
        Assert.Equal("a/b", created!.Folder);
    }

    [Fact]
    public async Task Config_OutOfRange_ReturnsBadRequest()
    {
        var response = await _client!.PutAsJsonAsync("/api/apiker/config",
            new ApikerConfig(30, 262144, 21, false, [], [], DateTimeOffset.UtcNow), WebJson);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task QueryInPath_SavesFieldsAndRejectsOtherValues()
    {
        var current = await _client!.GetFromJsonAsync<ApikerConfig>("/api/apiker/config", WebJson);
        Assert.Equal("keep", current!.QueryInPath);

        var rejected = await _client.PutAsJsonAsync("/api/apiker/config", current with { QueryInPath = "split" }, WebJson);
        Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);

        var saved = await _client.PutAsJsonAsync("/api/apiker/config", current with { QueryInPath = "fields" }, WebJson);
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        var read = await _client.GetFromJsonAsync<ApikerConfig>("/api/apiker/config", WebJson);
        Assert.Equal("fields", read!.QueryInPath);

        await _client.PutAsJsonAsync("/api/apiker/config", current, WebJson);
    }

    [Fact]
    public async Task PathView_UnderFields_SplitsTheQueryAndStoresNothing()
    {
        var config = await _client!.GetFromJsonAsync<ApikerConfig>("/api/apiker/config", WebJson);
        await _client.PutAsJsonAsync("/api/apiker/config", config! with { QueryInPath = "fields" }, WebJson);
        try
        {
            var response = await _client.PostAsJsonAsync("/api/apiker/path-view",
                new ApikerPathViewRequest { PathOrUrl = "/items?id={{id}}&flag" }, WebJson);

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var view = await response.Content.ReadFromJsonAsync<ApikerPathView>(WebJson);
            Assert.Equal("/items", view!.Path);
            Assert.Equal("/items?id={{id}}&flag", view.PathOrUrl);
            Assert.True(view.Params[0].IsPlaceholder);
            Assert.Null(view.Params[1].Value);
        }
        finally
        {
            await _client.PutAsJsonAsync("/api/apiker/config", config, WebJson);
        }
    }

    [Fact]
    public async Task PathView_WithoutAnyPath_IsBadRequest()
    {
        var response = await _client!.PostAsJsonAsync("/api/apiker/path-view", new ApikerPathViewRequest(), WebJson);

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

    [Fact]
    public async Task ModuleHeader_EnabledFalse_RoundTrips()
    {
        var module = await CreateModule("Headers", null);
        var headers = new[] { new ApikerHeader("X-A", "1", false) };

        var put = await _client!.PutAsJsonAsync($"/api/apiker/modules/{module.Id}",
            new ApikerModuleRequest(module.Name, module.ParentId, module.Description, headers), WebJson);
        put.EnsureSuccessStatusCode();

        var body = await put.Content.ReadAsStringAsync();
        Assert.Contains("\"enabled\":false", body, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ModuleHeader_Conditions_RoundTrip()
    {
        var module = await CreateModule("Conditions", null);
        var headers = new[]
        {
            new ApikerHeader(
                "X-Conditioned",
                "1",
                true,
                [new ApikerEnvironmentMatch("Staging", ApikerMatchMode.Contains)],
                [new ApikerEnvironmentMatch("Prod")]),
        };

        await UpdateModule(module.Id, new ApikerModuleRequest(module.Name, module.ParentId, module.Description, headers));

        var detail = await _client!.GetFromJsonAsync<JsonElement>($"/api/apiker/modules/{module.Id}", WebJson);
        var header = detail.GetProperty("module").GetProperty("headers")[0];
        var only = header.GetProperty("onlyInEnvironments")[0];
        Assert.Equal("Staging", only.GetProperty("name").GetString());
        Assert.Equal("contains", only.GetProperty("mode").GetString());
        Assert.Equal("Prod", header.GetProperty("exceptInEnvironments")[0].GetProperty("name").GetString());
    }

    private async Task<ApikerModule> CreateModule(string name, string? parentId)
    {
        var response = await _client!.PostAsJsonAsync("/api/apiker/modules",
            new ApikerModuleRequest(name, parentId), WebJson);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<ApikerModule>(WebJson))!;
    }

    private async Task<string> ImportPingFromFile(string moduleId)
    {
        const string json = """
            { "openapi": "3.0.3", "paths": { "/ping": { "get": { "operationId": "ping" } } } }
            """;
        using var form = new MultipartFormDataContent();
        form.Add(new StringContent("ping-spec"), "name");
        var file = new ByteArrayContent(System.Text.Encoding.UTF8.GetBytes(json));
        file.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json");
        form.Add(file, "file", "openapi.json");
        var import = await _client!.PostAsync($"/api/apiker/modules/{moduleId}/import/openapi", form);
        import.EnsureSuccessStatusCode();
        var detail = await _client.GetFromJsonAsync<JsonElement>($"/api/apiker/modules/{moduleId}", WebJson);
        return detail.GetProperty("requests")[0].GetProperty("id").GetString()!;
    }

    public async Task DisposeAsync()
    {
        _client?.Dispose();
        if (_app is not null) await _app.DisposeAsync();
    }

    public void Dispose() { }

    private async Task<JsonElement> UpdateModule(string id, object body)
    {
        var response = await _client!.PutAsJsonAsync($"/api/apiker/modules/{id}", body, WebJson);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>(WebJson);
    }

    private async Task<string[]> ModuleHeaderNames(string id)
    {
        var detail = await _client!.GetFromJsonAsync<JsonElement>($"/api/apiker/modules/{id}", WebJson);
        var headers = detail.GetProperty("module").GetProperty("headers");
        return headers.ValueKind == JsonValueKind.Array
            ? [.. headers.EnumerateArray().Select(h => h.GetProperty("name").GetString()!)]
            : [];
    }

    [Fact]
    public async Task UpdateModule_Headers_AreSavedTrimmedAndReturned()
    {
        var module = await CreateModule("Headers", null);

        await UpdateModule(module.Id, new
        {
            name = "Headers",
            headers = new[] { new { name = " X-User-Info ", value = " abc " } },
        });

        var detail = await _client!.GetFromJsonAsync<JsonElement>($"/api/apiker/modules/{module.Id}", WebJson);
        var header = detail.GetProperty("module").GetProperty("headers")[0];
        Assert.Equal("X-User-Info", header.GetProperty("name").GetString());
        Assert.Equal("abc", header.GetProperty("value").GetString());
    }

    [Fact]
    public async Task UpdateModule_WithoutHeaders_KeepsTheExistingOnes()
    {
        var module = await CreateModule("Keep", null);
        await UpdateModule(module.Id, new { name = "Keep", headers = new[] { new { name = "X-A", value = "1" } } });

        await UpdateModule(module.Id, new { name = "Renamed" });

        Assert.Equal(["X-A"], await ModuleHeaderNames(module.Id));
    }

    [Fact]
    public async Task UpdateModule_EmptyHeaders_ClearsThem()
    {
        var module = await CreateModule("Clear", null);
        await UpdateModule(module.Id, new { name = "Clear", headers = new[] { new { name = "X-A", value = "1" } } });

        await UpdateModule(module.Id, new { name = "Clear", headers = Array.Empty<object>() });

        Assert.Empty(await ModuleHeaderNames(module.Id));
    }

    [Theory]
    [InlineData("", "v")]
    [InlineData("Bad Name", "v")]
    [InlineData("X-A:", "v")]
    [InlineData("X-A", "line1\r\nX-Injected: 1")]
    public async Task UpdateModule_InvalidHeader_IsRejected(string name, string value)
    {
        var module = await CreateModule("Invalid", null);

        var response = await _client!.PutAsJsonAsync($"/api/apiker/modules/{module.Id}",
            new { name = "Invalid", headers = new[] { new { name, value } } }, WebJson);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Empty(await ModuleHeaderNames(module.Id));
    }

    [Fact]
    public async Task SharedStream_SendsAnApikerEvent_AfterAModuleIsCreated()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        using var response = await _client!.GetAsync("/api/events/stream", HttpCompletionOption.ResponseHeadersRead, cts.Token);
        Assert.Equal("text/event-stream", response.Content.Headers.ContentType?.MediaType);
        using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(cts.Token));

        Assert.Equal("data: connected", await reader.ReadLineAsync(cts.Token));
        // The notification snapshot comes last, so Apiker is being watched by now.
        await SkipToAsync("event: notifications");
        await CreateModule("Live", null);
        await SkipToAsync("event: apiker");

        async Task SkipToAsync(string expected)
        {
            string? line;
            do { line = await reader.ReadLineAsync(cts.Token); } while (line is not null && line != expected);
            Assert.Equal(expected, line);
        }
    }

    private ApikerApprovalStore Approvals() =>
        ApikerApprovalStore.For(Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions
            .GetRequiredService<JsonApikerStore>(_app!.Services).StorageDirectory);

    [Fact]
    public async Task Approvals_ListPending_ThenApprove_ThenSecondAnswerConflicts()
    {
        var request = Approvals().Create("mod-1", "DELETE", "http://x/a/1", null, "DELETE /a/{id}", "clean up", DateTimeOffset.UtcNow);

        var listed = await _client!.GetFromJsonAsync<List<ApikerApproval>>("/api/apiker/approvals", WebJson);
        Assert.Contains(listed!, a => a.Id == request.Id && a.Method == "DELETE" && a.Reason == "clean up");

        var approve = await _client.PostAsync($"/api/apiker/approvals/{request.Id}/approve", null);
        Assert.Equal(HttpStatusCode.OK, approve.StatusCode);
        Assert.Equal(ApikerApprovalStatus.Approved, Approvals().Find(request.Id)!.Status);

        var again = await _client.PostAsync($"/api/apiker/approvals/{request.Id}/deny", null);
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
    }

    [Fact]
    public async Task Approvals_DenyUnknown_IsNotFound()
    {
        var response = await _client!.PostAsync("/api/apiker/approvals/apr-missing/deny", null);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Approvals_DeniedRequest_LeavesThePendingList()
    {
        var request = Approvals().Create("mod-1", "POST", "http://x/a", "{}", "POST /a", "why", DateTimeOffset.UtcNow);

        await _client!.PostAsync($"/api/apiker/approvals/{request.Id}/deny", null);

        var listed = await _client.GetFromJsonAsync<List<ApikerApproval>>("/api/apiker/approvals", WebJson);
        Assert.DoesNotContain(listed!, a => a.Id == request.Id);
    }

    private ApikerAutoAllowStore AutoAllow() =>
        ApikerAutoAllowStore.For(Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions
            .GetRequiredService<JsonApikerStore>(_app!.Services).StorageDirectory);

    [Fact]
    public async Task Approvals_ApproveWithMinutes_OpensAWindowForThatModule()
    {
        var request = Approvals().Create("mod-win", "POST", "http://x/a", "{}", "POST /a", "why", DateTimeOffset.UtcNow);

        var response = await _client!.PostAsync($"/api/apiker/approvals/{request.Id}/approve?allowMinutes=15", null);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(AutoAllow().IsActive("mod-win", "POST"));
        Assert.False(AutoAllow().IsActive("mod-win", "DELETE"));
        var listed = await _client.GetFromJsonAsync<List<ApikerAutoAllow>>("/api/apiker/auto-allow", WebJson);
        Assert.Contains(listed!, a => a.ModuleId == "mod-win" && a.Method == "POST");

        var revoke = await _client.DeleteAsync("/api/apiker/auto-allow/mod-win?method=POST");
        Assert.Equal(HttpStatusCode.OK, revoke.StatusCode);
        Assert.False(AutoAllow().IsActive("mod-win", "POST"));
    }

    [Fact]
    public async Task Approvals_AWindowCoversOnlyTheApprovedMethod()
    {
        var request = Approvals().Create("mod-del", "DELETE", "http://x/a", null, "DELETE /a", "why", DateTimeOffset.UtcNow);

        await _client!.PostAsync($"/api/apiker/approvals/{request.Id}/approve?allowMinutes=15", null);

        Assert.True(AutoAllow().IsActive("mod-del", "DELETE"));
        Assert.False(AutoAllow().IsActive("mod-del", "POST"));
        Assert.False(AutoAllow().IsActive("mod-del", "PUT"));

        var revoke = await _client.DeleteAsync("/api/apiker/auto-allow/mod-del");
        Assert.Equal(HttpStatusCode.OK, revoke.StatusCode);
        Assert.False(AutoAllow().IsActive("mod-del", "DELETE"));
    }

    [Fact]
    public async Task Approvals_AWindowLongerThanADayIsRefused()
    {
        var request = Approvals().Create("mod-long", "POST", "http://x/a", null, "POST /a", "why", DateTimeOffset.UtcNow);

        var response = await _client!.PostAsync($"/api/apiker/approvals/{request.Id}/approve?allowMinutes=5000", null);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(ApikerApprovalStatus.Pending, Approvals().Find(request.Id)!.Status);
    }}
