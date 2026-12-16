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
    public void Resolve_ConditionalHeadersFollowTheActiveEnvironment()
    {
        var module = Module("m1") with
        {
            Headers =
            [
                new ApikerHeader("X-Always", "1"),
                new ApikerHeader("X-Only-Staging", "2", true, [new ApikerEnvironmentMatch("Staging")]),
                new ApikerHeader("X-Except-Staging", "3", true, null, [new ApikerEnvironmentMatch("Staging")]),
            ],
        };
        var staging = Env("e1", "m1", "Staging", "https://api.example.com", true) with
        {
            Headers = [new ApikerHeader("X-Env-Prod-Only", "4", true, [new ApikerEnvironmentMatch("Prod")])],
        };
        var dev = Env("e2", "m1", "Dev", "https://api.example.com") with
        {
            Headers = [new ApikerHeader("X-Env-Dev-Only", "5", true, [new ApikerEnvironmentMatch("Dev")])],
        };
        var snapshot = Snapshot([module], [staging, dev]);
        var request = Request("/x") with
        {
            Steps = [new ApikerHttpStep("http", "GET", "/x",
                [new ApikerHeader("X-Step-Dev-Only", "5", true, [new ApikerEnvironmentMatch("Dev")])], null)],
        };

        var inStaging = ApikerRequestResolver.Resolve(snapshot, request, "Staging", null, null, null)
            .Headers.Select(h => h.Name).ToList();
        var inDev = ApikerRequestResolver.Resolve(snapshot, request, "Dev", null, null, null)
            .Headers.Select(h => h.Name).ToList();

        Assert.Contains("X-Always", inStaging);
        Assert.Contains("X-Only-Staging", inStaging);
        Assert.DoesNotContain("X-Except-Staging", inStaging);
        Assert.DoesNotContain("X-Env-Dev-Only", inStaging);
        Assert.DoesNotContain("X-Env-Prod-Only", inStaging);
        Assert.DoesNotContain("X-Step-Dev-Only", inStaging);

        Assert.Contains("X-Always", inDev);
        Assert.DoesNotContain("X-Only-Staging", inDev);
        Assert.Contains("X-Except-Staging", inDev);
        Assert.Contains("X-Env-Dev-Only", inDev);
        Assert.DoesNotContain("X-Env-Prod-Only", inDev);
        Assert.Contains("X-Step-Dev-Only", inDev);
    }

    [Fact]
    public void Resolve_ConditionWithoutAnActiveEnvironment_IsSkipped()
    {
        var module = Module("m1") with
        {
            Headers = [new ApikerHeader("X-Only-Prod", "1", true, [new ApikerEnvironmentMatch("Prod")])],
        };
        var snapshot = Snapshot([module], []);

        var result = ApikerRequestResolver.Resolve(snapshot, Request("https://x.test/y"), null, null, null, null);

        Assert.DoesNotContain("X-Only-Prod", result.Headers.Select(h => h.Name));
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

    [Fact]
    public void Resolve_PathParameter_IsFilledAndEncodedFromVariables()
    {
        var snapshot = Snapshot([Module("m1")], [Env("e1", "m1", "dev", "https://api.example.com", true)]);

        var result = ApikerRequestResolver.Resolve(snapshot, Request("/items/{item_id}/tags/{tag}"), null, null, null,
            new Dictionary<string, string> { ["item_id"] = "a/b c", ["tag"] = "x" });

        Assert.Equal("https://api.example.com/items/a%2Fb%20c/tags/x", result.Url);
    }

    [Fact]
    public void Resolve_PathParameterWithoutValue_StaysInPlace()
    {
        var snapshot = Snapshot([Module("m1")], [Env("e1", "m1", "dev", "https://api.example.com", true)]);

        var result = ApikerRequestResolver.Resolve(snapshot, Request("/items/{item_id}"), null, null, null, null);

        Assert.Equal("https://api.example.com/items/{item_id}", result.Url);
    }

    [Fact]
    public void Resolve_UnfilledQueryPlaceholders_AreDropped()
    {
        var snapshot = Snapshot([Module("m1")], [Env("e1", "m1", "dev", "https://api.example.com", true)]);
        var request = Request("/items?q={{q}}&fixed=1&page={{page}}");

        var result = ApikerRequestResolver.Resolve(snapshot, request, null,
            new Dictionary<string, string> { ["page"] = "2" }, null, null);

        Assert.Equal("https://api.example.com/items?fixed=1&page=2", result.Url);
    }

    [Fact]
    public void Resolve_AllQueryPlaceholdersUnfilled_RemovesQuestionMark()
    {
        var snapshot = Snapshot([Module("m1")], [Env("e1", "m1", "dev", "https://api.example.com", true)]);

        var result = ApikerRequestResolver.Resolve(snapshot, Request("/items?verbose={{verbose}}"), null, null, null, null);

        Assert.Equal("https://api.example.com/items", result.Url);
    }

    private static ApikerModule HeaderModule(string id, string? parentId, params ApikerHeader[] headers) =>
        new(id, id, parentId, null, 0, Stamp, Stamp, headers);

    private static ApikerRequest RequestIn(string moduleId, params ApikerHeader[] stepHeaders) =>
        new("r1", moduleId, "item", [new ApikerHttpStep("http", "GET", "/x", stepHeaders, null)], "manual", null, null, Stamp, Stamp);

    private static string? HeaderValue(ApikerResolvedRequest result, string name) =>
        result.Headers.LastOrDefault(h => string.Equals(h.Name, name, StringComparison.OrdinalIgnoreCase))?.Value;

    [Fact]
    public void Resolve_ModuleHeaders_AreInheritedFromEveryAncestor()
    {
        var snapshot = Snapshot(
            [HeaderModule("root", null, new ApikerHeader("X-Root", "r"), new ApikerHeader("X-Shared", "from-root")),
             HeaderModule("mid", "root", new ApikerHeader("X-Shared", "from-mid")),
             HeaderModule("leaf", "mid", new ApikerHeader("X-Leaf", "l"))],
            []);

        var result = ApikerRequestResolver.Resolve(snapshot, RequestIn("leaf"), null, null, null, null);

        Assert.Equal("r", HeaderValue(result, "X-Root"));
        Assert.Equal("l", HeaderValue(result, "X-Leaf"));
        Assert.Equal("from-mid", HeaderValue(result, "X-Shared"));
        Assert.Single(result.Headers, h => h.Name == "X-Shared");
    }

    [Fact]
    public void Resolve_HeaderPrecedence_StepOverEnvironmentOverModule()
    {
        var env = new ApikerEnvironment("e1", "m1", "dev", "https://api.example.com",
            [new ApikerHeader("x-a", "env"), new ApikerHeader("X-B", "env")], true, Stamp, Stamp);
        var snapshot = Snapshot(
            [HeaderModule("m1", null, new ApikerHeader("X-A", "module"), new ApikerHeader("X-B", "module"), new ApikerHeader("X-C", "module"))],
            [env]);

        var result = ApikerRequestResolver.Resolve(snapshot, RequestIn("m1", new ApikerHeader("X-B", "step")), null, null, null, null);

        Assert.Equal("env", HeaderValue(result, "X-A"));
        Assert.Equal("step", HeaderValue(result, "X-B"));
        Assert.Equal("module", HeaderValue(result, "X-C"));
        Assert.Equal(3, result.Headers.Count);
    }

    [Fact]
    public void Resolve_ModuleHeaderValues_TakeVariables()
    {
        var snapshot = Snapshot([HeaderModule("m1", null, new ApikerHeader("Authorization", "Bearer {{token}}"))], []);

        var result = ApikerRequestResolver.Resolve(snapshot, RequestIn("m1"), null, null, null,
            new Dictionary<string, string> { ["token"] = "abc" });

        Assert.Equal("Bearer abc", HeaderValue(result, "Authorization"));
    }

    [Fact]
    public void Resolve_ModuleWithoutHeaders_IsUnchanged()
    {
        var snapshot = Snapshot([Module("m1")], []);

        Assert.Empty(ApikerRequestResolver.Resolve(snapshot, RequestIn("m1"), null, null, null, null).Headers);
    }

    [Fact]
    public void ApikerHeader_Enabled_DefaultsToTrue()
    {
        Assert.True(new ApikerHeader("n", "v").Enabled);
    }

    [Fact]
    public void Resolve_DisabledModuleHeader_IsNotSent()
    {
        var snapshot = Snapshot([HeaderModule("m1", null, new ApikerHeader("X-A", "1", false))], []);

        var result = ApikerRequestResolver.Resolve(snapshot, RequestIn("m1"), null, null, null, null);

        Assert.Empty(result.Headers);
    }

    [Fact]
    public void Resolve_DisabledHeader_DoesNotShadowInherited()
    {
        var snapshot = Snapshot(
            [HeaderModule("root", null, new ApikerHeader("X-A", "root")),
             HeaderModule("child", "root", new ApikerHeader("X-A", "child", false))],
            []);

        var result = ApikerRequestResolver.Resolve(snapshot, RequestIn("child"), null, null, null, null);

        Assert.Equal("root", HeaderValue(result, "X-A"));
        Assert.Single(result.Headers, h => h.Name == "X-A");
    }

    [Fact]
    public void Resolve_DisabledEnvironmentHeader_IsNotSent()
    {
        var env = new ApikerEnvironment("e1", "m1", "dev", "https://api.example.com",
            [new ApikerHeader("X-A", "env", false)], true, Stamp, Stamp);
        var snapshot = Snapshot([Module("m1")], [env]);

        var result = ApikerRequestResolver.Resolve(snapshot, RequestIn("m1"), null, null, null, null);

        Assert.DoesNotContain(result.Headers, h => h.Name == "X-A");
    }

    [Fact]
    public void Resolve_DisabledStepHeader_IsNotSent()
    {
        var snapshot = Snapshot([Module("m1")], []);

        var result = ApikerRequestResolver.Resolve(snapshot, RequestIn("m1", new ApikerHeader("X-A", "step", false)), null, null, null, null);

        Assert.DoesNotContain(result.Headers, h => h.Name == "X-A");
    }

    [Fact]
    public void Resolve_FormFields_ExplicitValuesWin_AndVariablesSubstitute()
    {
        var snapshot = Snapshot([Module("m1")], []);
        var request = new ApikerRequest("r1", "m1", "item",
            [new ApikerHttpStep("http", "POST", "/x", [], "stored", ApikerBodyType.UrlEncoded,
                [new ApikerFormField("stored", "s")])],
            "manual", null, null, Stamp, Stamp);

        var result = ApikerRequestResolver.Resolve(snapshot, request, null, null, null,
            new Dictionary<string, string> { ["id"] = "7" },
            ApikerBodyType.Multipart, [new ApikerFormField("item{{id}}", "v{{id}}")]);

        Assert.Equal(ApikerBodyType.Multipart, result.BodyType);
        Assert.Equal([new ApikerFormField("item7", "v7")], result.FormFields);
        Assert.Equal("stored", result.Body);
    }

    [Fact]
    public void Resolve_WithoutExplicitFormValues_KeepsTheStoredOnes()
    {
        var snapshot = Snapshot([Module("m1")], []);
        var request = new ApikerRequest("r1", "m1", "item",
            [new ApikerHttpStep("http", "POST", "/x", [], null, ApikerBodyType.UrlEncoded,
                [new ApikerFormField("a", "1")])],
            "manual", null, null, Stamp, Stamp);

        var result = ApikerRequestResolver.Resolve(snapshot, request, null, null, null, null);

        Assert.Equal(ApikerBodyType.UrlEncoded, result.BodyType);
        Assert.Equal([new ApikerFormField("a", "1")], result.FormFields);
    }

    [Fact]
    public void Resolve_FormFields_DropAContradictingContentTypeHeader()
    {
        // A Keycloak-style import keeps Content-Type: application/json on the
        // step; once the body is form fields, that header would make the server
        // read the form pairs as JSON and report every parameter as missing.
        var snapshot = Snapshot([Module("m1")], []);
        var request = new ApikerRequest("r1", "m1", "token",
            [new ApikerHttpStep("http", "POST", "https://auth.example.com/token",
                [new ApikerHeader("Content-Type", "application/json"), new ApikerHeader("Accept", "application/json")],
                null, ApikerBodyType.UrlEncoded,
                [new ApikerFormField("grant_type", "password"), new ApikerFormField("client_id", "app")])],
            "manual", null, null, Stamp, Stamp);

        var result = ApikerRequestResolver.Resolve(snapshot, request, null, null, null, null);

        Assert.DoesNotContain(result.Headers,
            h => string.Equals(h.Name, "Content-Type", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(result.Headers, h => h.Name == "Accept");
        Assert.Equal(ApikerBodyType.UrlEncoded, result.BodyType);
        Assert.Equal(2, result.FormFields!.Count);
    }

    [Fact]
    public void Resolve_MultipartFields_DropTheContentTypeHeaderToo()
    {
        // The multipart boundary is generated at send time, so even a stored
        // multipart/form-data header without it would break the request.
        var snapshot = Snapshot([Module("m1")], []);
        var request = new ApikerRequest("r1", "m1", "upload",
            [new ApikerHttpStep("http", "POST", "https://api.example.com/x",
                [new ApikerHeader("Content-Type", "multipart/form-data")],
                null, ApikerBodyType.Multipart,
                [new ApikerFormField("title", "hello")])],
            "manual", null, null, Stamp, Stamp);

        var result = ApikerRequestResolver.Resolve(snapshot, request, null, null, null, null);

        Assert.DoesNotContain(result.Headers,
            h => string.Equals(h.Name, "Content-Type", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Resolve_WithoutSendableFields_KeepsTheContentTypeHeader()
    {
        // Raw urlencoded text (or every row disabled) is not a form built from
        // fields, so the stored header keeps its old override behavior.
        var snapshot = Snapshot([Module("m1")], []);
        var request = new ApikerRequest("r1", "m1", "item",
            [new ApikerHttpStep("http", "POST", "https://api.example.com/x",
                [new ApikerHeader("Content-Type", "application/json")],
                "raw", ApikerBodyType.UrlEncoded,
                [new ApikerFormField("off", "x", Enabled: false)])],
            "manual", null, null, Stamp, Stamp);

        var result = ApikerRequestResolver.Resolve(snapshot, request, null, null, null, null);

        Assert.Contains(result.Headers, h => h.Name == "Content-Type");
    }
}
