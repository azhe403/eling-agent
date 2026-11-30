using Eling.Core.Apiker;
using Xunit;

namespace Eling.Core.Tests.Apiker;

public class ApikerResolverTests
{
    private static readonly DateTimeOffset Stamp = DateTimeOffset.Parse("2026-11-30T00:00:00Z");

    private static ApikerModule Module(string id, string? parentId = null) => new(id, id, parentId, null, 0, Stamp, Stamp);

    private static ApikerEnvironment Env(string id, string moduleId, string name, string baseUrl, bool isDefault = false) =>
        new(id, moduleId, name, baseUrl, [new ApikerHeader("Authorization", "Bearer {{token}}")], isDefault, Stamp, Stamp);

    private static ApikerRequest Request(string path, string? body = null) =>
        new("r1", "m1", "item", [new ApikerHttpStep("http", "GET", path, [], body)], "manual", null, null, Stamp, Stamp);

    private static ApikerSnapshot Snapshot(ApikerModule[] modules, ApikerEnvironment[] envs) =>
        new(modules, [], envs, [], []);

    [Fact]
    public void Resolve_JoinsBaseUrlAndPath_KeepingPrefix()
    {
        var snapshot = Snapshot([Module("m1")], [Env("e1", "m1", "dev", "https://api.example.com/v1", true)]);

        var result = ApikerRequestResolver.Resolve(snapshot, Request("/users"), null, null, null, null);

        Assert.Equal("https://api.example.com/v1/users", result.Url);
    }

    [Fact]
    public void Resolve_AbsolutePath_IgnoresEnvironment()
    {
        var snapshot = Snapshot([Module("m1")], [Env("e1", "m1", "dev", "https://api.example.com/v1", true)]);

        var result = ApikerRequestResolver.Resolve(snapshot, Request("https://other.example.com/x"), null, null, null, null);

        Assert.Equal("https://other.example.com/x", result.Url);
    }

    [Fact]
    public void EffectiveEnvironment_ExplicitThenModuleThenAncestor()
    {
        var snapshot = Snapshot(
            [Module("root"), Module("child", "root")],
            [Env("root-env", "root", "root-env", "https://root.example.com", true),
             Env("child-env", "child", "child-env", "https://child.example.com", true)]);

        Assert.Equal("root-env", ApikerRequestResolver.EffectiveEnvironment(snapshot, "child", "root-env")!.Name);
        Assert.Equal("child-env", ApikerRequestResolver.EffectiveEnvironment(snapshot, "child", null)!.Name);
        Assert.Equal("root-env", ApikerRequestResolver.EffectiveEnvironment(snapshot, "root", null)!.Name);
    }

    [Fact]
    public void Resolve_QueryOverridesSpecPlaceholder()
    {
        var snapshot = Snapshot([Module("m1")], [Env("e1", "m1", "dev", "https://api.example.com", true)]);
        var request = Request("/items?q={{q}}");

        var result = ApikerRequestResolver.Resolve(snapshot, request, null,
            new Dictionary<string, string> { ["q"] = "coffee" }, null, null);

        Assert.Equal("https://api.example.com/items?q=coffee", result.Url);
    }

    [Fact]
    public void Resolve_BodyOverride_AppliesForOneRun()
    {
        var snapshot = Snapshot([Module("m1")], []);
        var request = Request("/x", "original");

        var result = ApikerRequestResolver.Resolve(snapshot, request, null, null, "replacement", null);

        Assert.Equal("replacement", result.Body);
    }

    [Fact]
    public void Resolve_UnknownVariable_LeftVerbatim()
    {
        var snapshot = Snapshot([Module("m1")], [Env("e1", "m1", "dev", "https://api.example.com", true)]);

        var result = ApikerRequestResolver.Resolve(snapshot, Request("/x"), null, null, "hello {{missing}}", null);

        Assert.Equal("hello {{missing}}", result.Body);
        Assert.Equal("Bearer {{token}}", Assert.Single(result.Headers).Value);
    }

    [Fact]
    public void Resolve_KnownVariable_SubstitutesInHeaderAndBody()
    {
        var snapshot = Snapshot([Module("m1")], [Env("e1", "m1", "dev", "https://api.example.com", true)]);
        var variables = new Dictionary<string, string> { ["token"] = "secret" };

        var result = ApikerRequestResolver.Resolve(snapshot, Request("/x", "hi {{token}}"), null, null, null, variables);

        Assert.Equal("Bearer secret", Assert.Single(result.Headers).Value);
        Assert.Equal("hi secret", result.Body);
    }
}
