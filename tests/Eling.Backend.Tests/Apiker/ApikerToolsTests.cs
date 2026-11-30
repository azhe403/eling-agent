using System.Text.Json;
using Eling.Backend.Apiker;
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
    public void ToolCatalog_ContainsAllFiveApikerTools_InApikerGroup()
    {
        Assert.Equal(
            new[] { "apiker_modules", "apiker_requests", "apiker_specs", "apiker_run", "apiker_import_curl" },
            ToolCatalog.MembersOf(ToolCatalog.ApikerGroup));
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
        };
        var json = JsonSerializer.Serialize(parts);

        Assert.DoesNotContain("TOP-SECRET", json);
        Assert.DoesNotContain("api.example.com", json);
    }

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }
}
