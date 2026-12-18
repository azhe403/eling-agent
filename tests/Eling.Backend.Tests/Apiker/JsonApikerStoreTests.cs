using Eling.Backend.Apiker;
using Eling.Core.Apiker;
using Eling.Core.Scope;
using Microsoft.Extensions.Logging.Abstractions;

namespace Eling.Backend.Tests.Apiker;

public sealed class JsonApikerStoreTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(),
        $"eling-apiker-{Guid.NewGuid():N}");

    private static readonly DateTimeOffset Stamp = DateTimeOffset.Parse("2026-11-30T00:00:00Z");

    private JsonApikerStore NewStore()
    {
        Directory.CreateDirectory(_root);
        return new JsonApikerStore(new UserScope(_root), NullLogger<JsonApikerStore>.Instance);
    }

    private ApikerModule Module(string id, string name) => new(id, name, null, null, 0, Stamp, Stamp);

    private string IndexPath => Path.Combine(_root, "apiker", "apiker.json");

    [Fact]
    public void EmptyState_ReturnsEmptySnapshot()
    {
        var snapshot = NewStore().GetSnapshot();

        Assert.Empty(snapshot.Modules);
        Assert.Empty(snapshot.Requests);
        Assert.Empty(snapshot.Environments);
        Assert.Empty(snapshot.SpecSources);
        Assert.Empty(snapshot.ScratchEntries);
        Assert.True(File.Exists(IndexPath));
    }

    [Fact]
    public void Update_RoundTripsAllCollections()
    {
        var store = NewStore();
        var request = new ApikerRequest("r1", "m1", "getUsers", [], "manual", null, null, Stamp, Stamp);
        var env = new ApikerEnvironment("e1", "m1", "dev", "https://api.example.com/v1", [], true, Stamp, Stamp);
        var spec = new ApikerSpecSource("s1", "m1", "url", "https://api.example.com/openapi.json", null, "s1.json", "Api", "1.0", 3, false, null, null, null, null, null, Stamp, Stamp);

        var next = store.Update(current => current with
        {
            Modules = [.. current.Modules, Module("m1", "Users")],
            Requests = [.. current.Requests, request],
            Environments = [.. current.Environments, env],
            SpecSources = [.. current.SpecSources, spec],
        });

        var after = NewStore().GetSnapshot();
        Assert.Equal("Users", Assert.Single(after.Modules).Name);
        Assert.Equal("getUsers", Assert.Single(after.Requests).Name);
        Assert.Equal("https://api.example.com/v1", Assert.Single(after.Environments).BaseUrl);
        Assert.Equal(3, Assert.Single(after.SpecSources).OperationCount);
        Assert.Equal(next.Modules.Count, after.Modules.Count);
    }

    [Fact]
    public void CorruptIndex_FallsBackToLastGoodSnapshot()
    {
        var store = NewStore();
        store.Update(current => current with { Modules = [Module("m1", "Users")] });
        File.WriteAllText(IndexPath, "{ not json");

        var snapshot = store.GetSnapshot();

        Assert.Equal("Users", Assert.Single(snapshot.Modules).Name);
        Assert.Equal("{ not json", File.ReadAllText(IndexPath));
    }

    [Fact]
    public void ExternalWrite_RefreshedByStamp()
    {
        var first = NewStore();
        var second = NewStore();
        first.Update(current => current with { Modules = [Module("m1", "Users")] });

        Assert.Equal("Users", Assert.Single(second.GetSnapshot().Modules).Name);
    }

    [Fact]
    public async Task PayloadWriteReadDelete_RoundTrip()
    {
        var store = NewStore();
        await store.WritePayloadAsync("s1", "{\"openapi\":\"3.0.0\"}");

        Assert.Equal("{\"openapi\":\"3.0.0\"}", await store.ReadPayloadAsync("s1"));

        store.DeletePayload("s1");
        Assert.False(File.Exists(Path.Combine(_root, "apiker", "payloads", "s1.json")));
    }

    [Fact]
    public void BlankModuleName_DroppedOnMutation()
    {
        var store = NewStore();

        var snapshot = store.Update(current => current with { Modules = [Module("m1", "   ")] });

        Assert.Empty(snapshot.Modules);
    }

    [Fact]
    public void Header_WithoutEnabledField_ReadsAsTrue()
    {
        var store = NewStore();
        File.WriteAllText(IndexPath, """
            {
              "Modules": [ { "Id": "m1", "Name": "X", "ParentId": null, "Description": null, "SortOrder": 0, "CreatedAt": "2026-11-30T00:00:00+00:00", "UpdatedAt": "2026-11-30T00:00:00+00:00", "Headers": [ { "Name": "X-A", "Value": "1" } ] } ],
              "Requests": [], "Environments": [], "SpecSources": [], "ScratchEntries": []
            }
            """);

        var header = Assert.Single(Assert.Single(store.GetSnapshot().Modules).Headers!);

        Assert.True(header.Enabled);
    }

    [Fact]
    public void Header_EnabledFalse_IsPersistedIndented()
    {
        var store = NewStore();

        store.Update(current => current with
        {
            Modules = [Module("m1", "Users") with { Headers = [new ApikerHeader("X-A", "1", false)] }],
        });

        var file = File.ReadAllText(IndexPath);
        Assert.Contains("\"Enabled\": false", file);
        Assert.True(File.ReadAllLines(IndexPath).Length > 1, "file is written on a single line");
        var header = Assert.Single(Assert.Single(NewStore().GetSnapshot().Modules).Headers!);
        Assert.False(header.Enabled);
    }

    [Fact]
    public void OldMethodPrefixedName_IsNormalizedOnLoad()
    {
        var store = NewStore();
        File.WriteAllText(IndexPath, """
            {
              "Modules": [ { "Id": "m1", "Name": "X", "ParentId": null, "Description": null, "SortOrder": 0, "CreatedAt": "2026-11-30T00:00:00+00:00", "UpdatedAt": "2026-11-30T00:00:00+00:00" } ],
              "Requests": [
                { "Id": "r1", "ModuleId": "m1", "Name": "GET /api/memories", "Steps": [ { "Kind": "http", "Method": "GET", "PathOrUrl": "/api/memories", "Headers": [], "Body": null } ], "Source": "openapi", "SpecSourceId": "s1", "OperationId": null, "CreatedAt": "2026-11-30T00:00:00+00:00", "UpdatedAt": "2026-11-30T00:00:00+00:00", "Folder": null },
                { "Id": "r2", "ModuleId": "m1", "Name": "Get List Users", "Steps": [ { "Kind": "http", "Method": "GET", "PathOrUrl": "/users", "Headers": [], "Body": null } ], "Source": "manual", "SpecSourceId": null, "OperationId": null, "CreatedAt": "2026-11-30T00:00:00+00:00", "UpdatedAt": "2026-11-30T00:00:00+00:00", "Folder": null }
              ],
              "Environments": [], "SpecSources": [], "ScratchEntries": []
            }
            """);

        var requests = store.GetSnapshot().Requests;

        // The stripped name is shown at once, and the old name becomes the
        // operation id so a reimport still matches this request (and keeps its presets).
        var generated = requests.Single(r => r.Id == "r1");
        Assert.Equal("/api/memories", generated.Name);
        Assert.Equal("GET /api/memories", generated.OperationId);
        Assert.Equal("Get List Users", requests.Single(r => r.Id == "r2").Name);
    }

    [Fact]
    public void ManualMethodPrefixedName_IsNormalized_WithoutAnOperationId()
    {
        var store = NewStore();

        var snapshot = store.Update(current => current with
        {
            Modules = [Module("m1", "Users")],
            Requests = [new ApikerRequest("r1", "m1", "POST /orders", [], "manual", null, null, Stamp, Stamp)],
        });

        Assert.Equal("/orders", Assert.Single(snapshot.Requests).Name);
        Assert.Null(Assert.Single(snapshot.Requests).OperationId);
    }

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }
}
