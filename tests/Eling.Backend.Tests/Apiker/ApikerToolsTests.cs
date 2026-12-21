using System.Text.Json;
using Eling.Backend.Apiker;
using Eling.Backend.Mcp;
using Eling.Backend.Mcp.Tools;
using Eling.Backend.Tools;
using Eling.Core.Apiker;
using Eling.Core.Scope;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Eling.Backend.Tests.Apiker;

public sealed class ApikerToolsTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "eling-apikertools-" + Guid.NewGuid().ToString("N"));
    private static readonly DateTimeOffset Stamp = DateTimeOffset.Parse("2026-11-30T00:00:00Z");

    private JsonApikerStore Store
    {
        get
        {
            Directory.CreateDirectory(_root);
            return new JsonApikerStore(new UserScope(_root), NullLogger<JsonApikerStore>.Instance);
        }
    }

    [Fact]
    public void ToolCatalog_ContainsAllNineApikerTools_InApikerGroup()
    {
        Assert.Equal(
            new[] { "apiker_modules", "apiker_requests", "apiker_environments", "apiker_specs", "apiker_run", "apiker_import_curl", "apiker_presets", "apiker_save_preset", "apiker_delete_preset" },
            ToolCatalog.MembersOf(ToolCatalog.ApikerGroup));
    }

    [Fact]
    public async Task Presets_ReturnsIdsAndNamesOnly()
    {
        var store = Store;
        ApikerPresetsStore.Add(store.StorageDirectory, "r1", "prod", "{\"query\":{\"secret\":\"TOP-SECRET\"}}", Stamp);

        var items = await new ApikerPresetsTool(store).PresetsAsync();

        var item = Assert.Single(items);
        Assert.Equal("r1", item.RequestId);
        Assert.Equal("prod", item.Name);
        Assert.DoesNotContain("TOP-SECRET", JsonSerializer.Serialize(item));
    }

    [Fact]
    public async Task SavePreset_CreatesThenUpdatesById()
    {
        var store = Store;
        store.Update(current => current with
        {
            Modules = [new ApikerModule("m1", "Users", null, null, 0, Stamp, Stamp)],
            Requests = [new ApikerRequest("r1", "m1", "getUsers",
                [new ApikerHttpStep("http", "GET", "https://api.example.com/x", [], null)],
                "manual", null, null, Stamp, Stamp)],
        });
        var tool = new ApikerSavePresetTool(store);

        var created = await tool.SaveAsync("r1", "prod", "{\"query\":{\"a\":\"1\"}}");
        Assert.True(created.Ok);
        var updated = await tool.SaveAsync("r1", "prod-2", "{\"query\":{\"a\":\"2\"}}", created.Id);

        Assert.True(updated.Ok);
        var preset = Assert.Single(ApikerPresetsStore.All(store.StorageDirectory));
        Assert.Equal("prod-2", preset.Name);
        Assert.Contains("\"a\":\"2\"", preset.Inputs);
    }

    [Fact]
    public async Task SavePreset_UnknownRequest_ReturnsError()
    {
        var result = await new ApikerSavePresetTool(Store).SaveAsync("nope", "prod", "{}");

        Assert.False(result.Ok);
        Assert.Contains("request not found", result.Error);
    }

    [Fact]
    public async Task SavePreset_ScratchEntryId_IsAccepted()
    {
        var store = Store;
        store.Update(current => current with
        {
            ScratchEntries = [new ApikerScratchEntry("s1", "lint", [], [], Stamp, Stamp)],
        });

        var result = await new ApikerSavePresetTool(store).SaveAsync("s1", "prod", "{}");

        Assert.True(result.Ok);
        Assert.Equal("s1", Assert.Single(ApikerPresetsStore.All(store.StorageDirectory)).RequestId);
    }

    [Fact]
    public async Task DeletePreset_RemovesIt()
    {
        var store = Store;
        var preset = Assert.Single(ApikerPresetsStore.Add(store.StorageDirectory, "r1", "prod", "{}", Stamp));

        var result = await new ApikerDeletePresetTool(store).DeleteAsync(preset.Id);

        Assert.True(result.Ok);
        Assert.Empty(ApikerPresetsStore.All(store.StorageDirectory));
    }

    [Fact]
    public async Task Modules_ReturnsIdsAndNamesOnly()
    {
        var store = Store;
        store.Update(current => current with
        {
            Modules = [new ApikerModule("m1", "Users", null, "secret description", 0, Stamp, Stamp)],
        });

        var nodes = await new ApikerModulesTool(store).ModulesAsync();

        var module = Assert.Single(nodes);
        Assert.Equal("m1", module.Id);
        Assert.Equal("Users", module.Name);
    }

    [Fact]
    public async Task Requests_ReturnsNamesAndIdsOnly()
    {
        var store = Store;
        store.Update(current => current with
        {
            Modules = [new ApikerModule("m1", "Users", null, null, 0, Stamp, Stamp)],
            Requests = [new ApikerRequest("r1", "m1", "getUsers",
                [new ApikerHttpStep("http", "GET", "https://secret.example.com/x", [], "secret body")],
                "manual", null, null, Stamp, Stamp)],
        });

        var items = await new ApikerRequestsTool(store).RequestsAsync("m1");

        var item = Assert.Single(items);
        Assert.Equal("r1", item.Id);
        Assert.Equal("getUsers", item.Name);
        var json = JsonSerializer.Serialize(item);
        Assert.DoesNotContain("secret.example.com", json);
        Assert.DoesNotContain("secret body", json);
    }

    [Fact]
    public async Task Environments_ReturnsIdsAndNamesOnly()
    {
        var store = Store;
        store.Update(current => current with
        {
            Modules = [new ApikerModule("m1", "Users", null, null, 0, Stamp, Stamp)],
            Environments = [new ApikerEnvironment("e1", "m1", "prod", "https://secret.example.com",
                [new ApikerHeader("Authorization", "Bearer TOP-SECRET")], true, Stamp, Stamp)],
        });

        var items = await new ApikerEnvironmentsTool(store).EnvironmentsAsync();

        var item = Assert.Single(items);
        Assert.Equal("e1", item.Id);
        Assert.Equal("m1", item.ModuleId);
        Assert.Equal("prod", item.Name);
        var json = JsonSerializer.Serialize(item);
        Assert.DoesNotContain("secret.example.com", json);
        Assert.DoesNotContain("TOP-SECRET", json);
    }

    [Fact]
    public async Task Environments_FilterByModuleAndName()
    {
        var store = Store;
        store.Update(current => current with
        {
            Modules = [new ApikerModule("m1", "One", null, null, 0, Stamp, Stamp), new ApikerModule("m2", "Two", null, null, 1, Stamp, Stamp)],
            Environments =
            [
                new ApikerEnvironment("e1", "m1", "Dev", "https://a.example.com", [], true, Stamp, Stamp),
                new ApikerEnvironment("e2", "m1", "Prod", "https://b.example.com", [], false, Stamp, Stamp),
                new ApikerEnvironment("e3", "m2", "Dev", "https://c.example.com", [], true, Stamp, Stamp),
            ],
        });
        var tool = new ApikerEnvironmentsTool(store);

        var byModule = await tool.EnvironmentsAsync(moduleId: "m1");
        Assert.Equal(new[] { "e1", "e2" }, byModule.Select(e => e.Id));

        var byName = await tool.EnvironmentsAsync(name: "dev");
        Assert.Equal(new[] { "e1", "e3" }, byName.Select(e => e.Id));
    }

    [Fact]
    public void UpdateIfCurrent_StaleVersion_IsRefusedWithTheServerCopy()
    {
        var store = Store;
        var preset = Assert.Single(ApikerPresetsStore.Add(store.StorageDirectory, "r1", "prod", "{\"body\":\"a\"}", Stamp));
        var stale = preset.UpdatedAt;

        // Another writer (an agent or a dashboard) changes it first.
        Assert.True(ApikerPresetsStore.UpdateIfCurrent(store.StorageDirectory, preset.Id, null, "{\"body\":\"b\"}", stale, Stamp.AddMinutes(1)).Ok);

        var outcome = ApikerPresetsStore.UpdateIfCurrent(store.StorageDirectory, preset.Id, null, "{\"body\":\"dash\"}", stale, Stamp.AddMinutes(2));

        Assert.False(outcome.Ok);
        Assert.True(outcome.Conflict);
        Assert.Equal("{\"body\":\"b\"}", outcome.Preset!.Inputs);
        Assert.Equal("{\"body\":\"b\"}", Assert.Single(ApikerPresetsStore.All(store.StorageDirectory)).Inputs);
    }

    [Fact]
    public void UpdateIfCurrent_CurrentVersion_WritesAndReturnsTheNewCopy()
    {
        var store = Store;
        var preset = Assert.Single(ApikerPresetsStore.Add(store.StorageDirectory, "r1", "prod", "{}", Stamp));

        var outcome = ApikerPresetsStore.UpdateIfCurrent(store.StorageDirectory, preset.Id, "prod-2", "{\"body\":\"x\"}", preset.UpdatedAt, Stamp.AddMinutes(1));

        Assert.True(outcome.Ok);
        Assert.False(outcome.Conflict);
        Assert.Equal("prod-2", outcome.Preset!.Name);
        Assert.Equal(Stamp.AddMinutes(1), outcome.Preset.UpdatedAt);
    }

    [Fact]
    public void UpdateIfCurrent_NoVersion_KeepsLastWriteWins()
    {
        var store = Store;
        var preset = Assert.Single(ApikerPresetsStore.Add(store.StorageDirectory, "r1", "prod", "{}", Stamp));

        var outcome = ApikerPresetsStore.UpdateIfCurrent(store.StorageDirectory, preset.Id, null, "{\"body\":\"x\"}", null, Stamp.AddMinutes(1));

        Assert.True(outcome.Ok);
        Assert.Equal("{\"body\":\"x\"}", outcome.Preset!.Inputs);
    }

    [Fact]
    public async Task ImportCurl_PersistsToScratchpad()
    {
        var store = Store;

        var result = await new ApikerImportCurlTool(store).ImportAsync("lint", "curl -X POST https://api.example.com/x");

        Assert.True(result.Ok);
        Assert.Null(result.Error);
        Assert.Single(store.GetSnapshot().ScratchEntries);
    }

    [Fact]
    public async Task Tools_NeverExposeEnvironmentHeaderValues()
    {
        var store = Store;
        store.Update(current => current with
        {
            Environments = [new ApikerEnvironment("e1", "m1", "dev", "https://api.example.com/v1",
                [new ApikerHeader("Authorization", "Bearer TOP-SECRET")], true, Stamp, Stamp)],
        });

        var parts = new object?[]
        {
            await new ApikerModulesTool(store).ModulesAsync(),
            await new ApikerRequestsTool(store).RequestsAsync("m1"),
            await new ApikerSpecsTool(store).SpecsAsync(),
            await new ApikerEnvironmentsTool(store).EnvironmentsAsync(),
        };
        var json = JsonSerializer.Serialize(parts);

        Assert.DoesNotContain("TOP-SECRET", json);
        Assert.DoesNotContain("api.example.com", json);
    }

    [Fact]
    public void ServerInstructions_MentionEveryApikerTool()
    {
        foreach (var tool in ToolCatalog.MembersOf(ToolCatalog.ApikerGroup))
            Assert.Contains(tool, ServerInstructions.Default, StringComparison.Ordinal);
        Assert.Contains("`preset`", ServerInstructions.Default, StringComparison.Ordinal);
        // Agents should reach for Apiker before hand-writing a request client.
        Assert.Contains("temporary request client", ServerInstructions.Default, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void FindPreset_IdBeatsName_AndNewestNameWins()
    {
        var old = new ApikerPreset("p1", "r1", "prod", "{}", Stamp, Stamp);
        var newest = new ApikerPreset("p2", "r1", "prod", "{}", Stamp.AddMinutes(1), Stamp.AddMinutes(1));
        var other = new ApikerPreset("p3", "r2", "prod", "{}", Stamp, Stamp);
        var all = new[] { old, newest, other };

        Assert.Equal("p1", ApikerPresetsStore.Find(all, "r1", "p1")?.Id);
        Assert.Equal("p2", ApikerPresetsStore.Find(all, "r1", "prod")?.Id);
        Assert.Null(ApikerPresetsStore.Find(all, "r1", "missing"));
    }

    [Fact]
    public void ResolveRunPreset_Unknown_ReturnsCodedError()
    {
        var outcome = ApikerRunPreset.Resolve([], "r1", "prod", null, null, null);

        Assert.Null(outcome.Values);
        Assert.Equal("preset_not_found", outcome.ErrorCode);
    }

    [Fact]
    public void ResolveRunPreset_MergesInputsAsDefaults()
    {
        var preset = new ApikerPreset("p1", "r1", "prod",
            "{\"query\":{\"page\":\"2\"},\"body\":\"{\\\"x\\\":1}\"}", Stamp, Stamp);

        var outcome = ApikerRunPreset.Resolve([preset], "r1", "prod",
            new Dictionary<string, string> { ["page"] = "9" }, null, null);

        Assert.Null(outcome.ErrorCode);
        Assert.Equal("9", outcome.Values!.Query["page"]);
        Assert.Equal("{\"x\":1}", outcome.Values.Body);
    }

    [Fact]
    public void ResolveRunPreset_UnreadableInputs_ReturnsCodedError()
    {
        var preset = new ApikerPreset("p1", "r1", "prod", "not json", Stamp, Stamp);

        var outcome = ApikerRunPreset.Resolve([preset], "r1", "prod", null, null, null);

        Assert.Equal("invalid_preset", outcome.ErrorCode);
    }

    [Fact]
    public void ResolveRunPreset_RestoresTheFormBody()
    {
        var preset = new ApikerPreset("p1", "r1", "form",
            """{"bodyType":"multipart","formFields":[{"name":"a","value":"1"},{"name":"f","value":"x.txt","isFile":true}]}""",
            Stamp, Stamp);

        var outcome = ApikerRunPreset.Resolve([preset], "r1", "form", null, null, null);

        Assert.Null(outcome.ErrorCode);
        Assert.Equal(ApikerBodyType.Multipart, outcome.Values!.BodyType);
        Assert.Equal(
            [new ApikerFormField("a", "1"), new ApikerFormField("f", "x.txt", IsFile: true)],
            outcome.Values.FormFields);
    }

    [Fact]
    public async Task RunTool_FormFieldsReachTheExecutor_AsAFormBody()
    {
        // GET keeps the run out of the approval gate; the body plumbing is the
        // same for every method.
        var store = Store;
        store.Update(current => current with
        {
            Modules = [new ApikerModule("m1", "Auth", null, null, 0, Stamp, Stamp)],
            Requests = [new ApikerRequest("r1", "m1", "token",
                [new ApikerHttpStep("http", "GET", "https://api.example.com/token",
                    [new ApikerHeader("Content-Type", "application/json")], null)],
                "manual", null, null, Stamp, Stamp)],
        });
        var handler = new CaptureHandler();
        var tool = new ApikerRunTool(
            store,
            new ApikerConfigStore(new UserScope(_root), NullLogger<ApikerConfigStore>.Instance),
            new ApikerHttpExecutor(handler));

        var result = await tool.RunAsync(
            requestId: "r1",
            bodyType: "urlencoded",
            formFields:
            [
                new ApikerFormFieldInput("grant_type", "password"),
                new ApikerFormFieldInput("client_id", "app"),
            ]);

        Assert.True(result.Ok);
        Assert.Equal("application/x-www-form-urlencoded", handler.MediaType);
        Assert.Equal("grant_type=password&client_id=app", handler.Body);
    }

    private sealed class CaptureHandler : HttpMessageHandler
    {
        public string? MediaType { get; private set; }
        public string? Body { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            MediaType = request.Content?.Headers.ContentType?.MediaType;
            Body = request.Content?.ReadAsStringAsync(cancellationToken).GetAwaiter().GetResult();
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new StringContent("ok"),
            });
        }
    }

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }
}
