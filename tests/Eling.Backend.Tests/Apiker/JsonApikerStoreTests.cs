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

    private string IndexPath => Path.Combine(_root, "config", "apiker", "apiker.json");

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
        Assert.False(File.Exists(Path.Combine(_root, "config", "apiker", "payloads", "s1.json")));
    }

    [Fact]
    public void BlankModuleName_DroppedOnMutation()
    {
        var store = NewStore();

        var snapshot = store.Update(current => current with { Modules = [Module("m1", "   ")] });

        Assert.Empty(snapshot.Modules);
    }

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }
}
