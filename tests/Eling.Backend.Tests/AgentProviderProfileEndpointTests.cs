using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Eling.Backend.Agent.Infrastructure.ClaudeCode;
using Eling.Backend.Agent.Ports;
using Eling.Backend.Agent.Services;
using Eling.Backend.Bootstrap;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Eling.Backend.Tests;

/// <summary>The provider routes over real HTTP, with a stub API provider and a fake Claude Code.</summary>
[Collection(ElingDataDirCollection.Name)]
public sealed class AgentProviderProfileEndpointTests : IAsyncLifetime
{
    private const string Root = "/api/agent/provider";
    private const string Key = "sk-test-secret-1234";

    private readonly string _dir = Directory.CreateTempSubdirectory("eling-provider-http-").FullName;
    private WebApplication _provider = null!;
    private WebApplication _app = null!;
    private HttpClient _client = null!;
    private string _authorization = "";

    public async Task InitializeAsync()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        _provider = builder.Build();
        _provider.MapGet("/models", () => Results.Ok(new { data = new object[] { new { id = "m1", context_length = 131072 }, new { id = "m2" } } }));
        _provider.MapPost("/chat/completions", (HttpContext ctx) =>
        {
            _authorization = ctx.Request.Headers.Authorization.ToString();
            return Results.Ok(new { });
        });
        // Some gateways repeat the key they were sent.
        _provider.MapFallback((HttpContext ctx) => Results.Text($"bad key: {ctx.Request.Headers.Authorization}", statusCode: 401));
        await _provider.StartAsync();

        _app = TestAppBuilder.CreateSelfContained(dashboardPort: FreePort());
        await _app.StartAsync();
        _client = new HttpClient(new EnvelopeTestHandler { InnerHandler = new HttpClientHandler() }) { BaseAddress = new Uri(_app.Urls.First()) };
    }

    [Fact]
    public async Task Profiles_AreCreatedUpdatedOrderedAndDeleted()
    {
        Assert.Equal(0, (await GetAsync("/profiles")).GetArrayLength());
        var one = await CreateAsync(new { name = " One ", kind = "api", baseUrl = "http://one/v1", model = "m1", apiKey = Key });
        var two = await CreateAsync(new { name = "Two", kind = "api", enabled = false });
        Assert.Equal("One", Text(one, "name"));
        Assert.Equal("api", Text(one, "kind"));
        Assert.True(one.GetProperty("enabled").GetBoolean());
        Assert.True(one.GetProperty("hasKey").GetBoolean());
        Assert.True(one.GetProperty("isDefault").GetBoolean());
        Assert.Equal(JsonValueKind.Null, one.GetProperty("programPath").ValueKind);
        Assert.Equal(0, one.GetProperty("modelsCached").GetArrayLength());
        Assert.False(two.GetProperty("enabled").GetBoolean());
        Assert.False(two.GetProperty("isDefault").GetBoolean());

        // Omitted values stay, an empty key keeps the stored one, and an empty model clears it.
        var updated = await SendAsync(HttpMethod.Put, $"/profiles/{Id(one)}", new { name = "one", model = "", apiKey = "" });
        Assert.Equal("one", Text(updated, "name"));
        Assert.Equal("http://one/v1", Text(updated, "baseUrl"));
        Assert.Equal(JsonValueKind.Null, updated.GetProperty("model").ValueKind);
        Assert.True(updated.GetProperty("hasKey").GetBoolean());
        Assert.Equal(Key, Store.GetList().Profiles[0].ApiKey);

        await SendAsync(HttpMethod.Put, $"/profiles/{Id(two)}", new { enabled = true, baseUrl = "http://two/v1" });
        var ordered = await SendAsync(HttpMethod.Put, "/profiles/order", new { ids = new[] { Id(two), Id(one) } });
        Assert.Equal([Id(two), Id(one)], ordered.EnumerateArray().Select(Id));
        Assert.Equal([true, false], ordered.EnumerateArray().Select(p => p.GetProperty("isDefault").GetBoolean()));
        Assert.Equal("http://two/v1", Text(await GetAsync("/"), "baseUrl"));

        Assert.Equal(HttpStatusCode.NoContent, await StatusAsync(HttpMethod.Delete, $"/profiles/{Id(two)}"));
        Assert.Equal(HttpStatusCode.NoContent, await StatusAsync(HttpMethod.Delete, $"/profiles/{Id(one)}"));
        Assert.Equal(0, (await GetAsync("/profiles")).GetArrayLength());
    }

    [Fact]
    public async Task AnOrderThatIsNotTheWholeList_Returns409_AndChangesNothing()
    {
        var one = Id(await CreateAsync(new { name = "One" }));
        var two = Id(await CreateAsync(new { name = "Two" }));
        string[][] stale = [[one], [], [one, one], [two, one, one], [two, one, "nope"], [two, "01jz0000000000000000000000"]];
        foreach (var ids in stale)
        {
            Assert.Equal(HttpStatusCode.Conflict, await StatusAsync(HttpMethod.Put, "/profiles/order", new { ids }));
        }

        Assert.Equal(HttpStatusCode.Conflict, await StatusAsync(HttpMethod.Put, "/profiles/order", new { }));
        Assert.Equal([one, two], (await GetAsync("/profiles")).EnumerateArray().Select(Id));
    }

    [Fact]
    public async Task InvalidValues_Return400_AndUnknownIds404()
    {
        var one = Id(await CreateAsync(new { name = "One", baseUrl = "http://one/v1" }));
        await CreateAsync(new { name = "Two" });
        object[] invalid =
        [
            new { name = "" },
            new { name = "ONE" },
            new { name = new string('x', 65) },
            new { name = "Three", kind = "other" },
            new { name = "Three", baseUrl = "localhost:11434" },
            new { name = "Three", baseUrl = "file:///etc/passwd" },
            new { name = "Three", apiKey = "a\nb" },
            new { name = "Three", programPath = "/usr/bin/claude" }
        ];
        foreach (var body in invalid)
        {
            Assert.Equal(HttpStatusCode.BadRequest, await StatusAsync(HttpMethod.Post, "/profiles", body));
        }

        object[] invalidUpdates = [new { name = "two" }, new { name = " " }, new { baseUrl = "" }, new { kind = "claude-code" }];
        foreach (var body in invalidUpdates)
        {
            Assert.Equal(HttpStatusCode.BadRequest, await StatusAsync(HttpMethod.Put, $"/profiles/{one}", body));
        }

        Assert.Equal(2, (await GetAsync("/profiles")).GetArrayLength());
        foreach (var id in new[] { "nope", "01jz0000000000000000000000" })
        {
            Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(HttpMethod.Put, $"/profiles/{id}", new { name = "x" }));
            Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(HttpMethod.Delete, $"/profiles/{id}"));
            Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(HttpMethod.Get, $"/profiles/{id}/status"));
            Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(HttpMethod.Post, $"/profiles/{id}/test", new { }));
            Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(HttpMethod.Post, $"/profiles/{id}/models"));
        }
    }

    [Fact]
    public async Task ApiChecks_UseTheirOwnProfile_AndUnsavedValues()
    {
        var url = _provider.Urls.First();
        await CreateAsync(new { name = "Other", baseUrl = "http://127.0.0.1:1", apiKey = "other-key-123" });
        var id = Id(await CreateAsync(new { name = "Stub", model = "m1", apiKey = Key }));
        Assert.Equal("not_configured", Text(await GetAsync($"/profiles/{id}/status"), "state"));
        Assert.Equal(HttpStatusCode.BadRequest, await StatusAsync(HttpMethod.Post, $"/profiles/{id}/models"));
        Assert.False((await SendAsync(HttpMethod.Post, $"/profiles/{id}/test", new { })).GetProperty("ok").GetBoolean());

        // The stored key was not entered for this address, so it is not sent there.
        var refused = await SendAsync(HttpMethod.Post, $"/profiles/{id}/test", new { baseUrl = url, apiKey = "" });
        Assert.False(refused.GetProperty("ok").GetBoolean());
        Assert.Contains("Enter the key again", Text(refused, "message"));
        Assert.Empty(_authorization);
        Assert.True((await SendAsync(HttpMethod.Post, $"/profiles/{id}/test", new { baseUrl = url, apiKey = "unsaved" })).GetProperty("ok").GetBoolean());
        Assert.Equal("Bearer unsaved", _authorization);
        Assert.Null(Store.GetList().Profiles[1].BaseUrl);

        Assert.False((await SendAsync(HttpMethod.Put, $"/profiles/{id}", new { baseUrl = url })).GetProperty("hasKey").GetBoolean());
        Assert.True((await SendAsync(HttpMethod.Put, $"/profiles/{id}", new { apiKey = Key })).GetProperty("hasKey").GetBoolean());
        Assert.True((await SendAsync(HttpMethod.Post, $"/profiles/{id}/test", new { baseUrl = url + "/" })).GetProperty("ok").GetBoolean());
        Assert.Equal($"Bearer {Key}", _authorization);
        Assert.Equal("ok", Text(await GetAsync($"/profiles/{id}/status"), "state"));
        var models = await SendAsync(HttpMethod.Post, $"/profiles/{id}/models", null);
        Assert.Equal(["m1", "m2"], models.GetProperty("models").EnumerateArray().Select(m => m.GetString()));
        Assert.Equal("""{"m1":131072}""", models.GetProperty("contextSizes").GetRawText().Replace(" ", "").ReplaceLineEndings(""));
        var profiles = await GetAsync("/profiles");
        Assert.Equal([0, 2], profiles.EnumerateArray().Select(p => p.GetProperty("modelsCached").GetArrayLength()));
    }

    [Fact]
    public async Task EnteredContextSizes_ComeFirst_AndSurviveLoadingTheModels()
    {
        var id = Id(await CreateAsync(new { name = "Stub", baseUrl = _provider.Urls.First() }));
        var path = $"/profiles/{id}";
        await SendAsync(HttpMethod.Put, path, new { manualContextSizes = new Dictionary<string, long> { ["m1"] = 64_000, ["Vendor/M2"] = 200_000 } });
        await SendAsync(HttpMethod.Post, $"{path}/models", null);
        await SendAsync(HttpMethod.Put, path, new { name = "Renamed" });

        var sizes = (await GetAsync("/profiles"))[0].GetProperty("contextSizes");
        Assert.Equal(64_000, sizes.GetProperty("m1").GetInt64());
        Assert.Equal(200_000, sizes.GetProperty("Vendor/M2").GetInt64());
        Assert.Equal(HttpStatusCode.BadRequest, await StatusAsync(HttpMethod.Put, path, new { manualContextSizes = new Dictionary<string, long> { ["m1"] = 5 } }));

        var cleared = await SendAsync(HttpMethod.Put, path, new { manualContextSizes = new Dictionary<string, long>() });
        Assert.Equal(131_072, cleared.GetProperty("contextSizes").GetProperty("m1").GetInt64());
        Assert.Empty(cleared.GetProperty("manualContextSizes").EnumerateObject());
    }

    [Fact]
    public async Task ModelsOfClaudeCode_StayKnown_WhenItDoesNotAnswer()
    {
        var id = Id(await CreateAsync(new { name = "C", kind = "claude-code" }));
        var stored = Store.GetList().Profiles[0].Id;
        var none = new Dictionary<string, string>();
        Store.SetClaudeModels(stored, new ClaudeCodeModels(["opus", "v-5"], new Dictionary<string, long> { ["opus"] = 1_000_000 }, new Dictionary<string, string> { ["opus"] = "Opus 6" }));
        Store.SetClaudeModels(stored, new ClaudeCodeModels(["opus"], new Dictionary<string, long>(), none));

        var profile = (await GetAsync("/profiles"))[0];
        Assert.Equal(id, Id(profile));
        Assert.Equal(["opus", "v-5"], profile.GetProperty("modelsCached").EnumerateArray().Select(model => model.GetString()));
        Assert.Equal("Opus 6", profile.GetProperty("modelLabels").GetProperty("opus").GetString());
        Assert.Equal(1_000_000, profile.GetProperty("contextSizes").GetProperty("opus").GetInt64());
    }

    [Fact]
    public async Task HiddenModels_AreKept_UntilTheyAreReplaced()
    {
        var created = await CreateAsync(new { name = "Stub", baseUrl = _provider.Urls.First() });
        Assert.Equal(0, created.GetProperty("hiddenModels").GetArrayLength());
        var path = $"/profiles/{Id(created)}";
        await SendAsync(HttpMethod.Put, path, new { hiddenModels = new[] { "m2", " m1 ", "m2" } });
        await SendAsync(HttpMethod.Post, $"{path}/models", null);

        var renamed = await SendAsync(HttpMethod.Put, path, new { name = "Renamed" });
        Assert.Equal(["m1", "m2"], renamed.GetProperty("hiddenModels").EnumerateArray().Select(model => model.GetString()));
        Assert.Equal(HttpStatusCode.BadRequest, await StatusAsync(HttpMethod.Put, path, new { hiddenModels = new[] { " " } }));
        var cleared = await SendAsync(HttpMethod.Put, path, new { hiddenModels = Array.Empty<string>() });
        Assert.Equal(0, cleared.GetProperty("hiddenModels").GetArrayLength());
    }

    [Fact]
    public async Task AnEstimate_IsKeptApart_AndGivesWayToAKnownSize()
    {
        var id = Id(await CreateAsync(new { name = "Stub", baseUrl = _provider.Urls.First() }));
        var estimates = new Dictionary<string, long> { ["m1"] = 1_000_000, ["m2"] = 1_000_000 };
        Store.SetModelsCached(Store.GetList().Profiles[0].Id, ["m1", "m2"], estimates: estimates);
        await SendAsync(HttpMethod.Put, $"/profiles/{id}", new { manualContextSizes = new Dictionary<string, long> { ["m1"] = 64_000 } });

        var profile = (await GetAsync("/profiles"))[0];
        Assert.Equal(64_000, Assert.Single(profile.GetProperty("contextSizes").EnumerateObject()).Value.GetInt64());
        Assert.Equal("m2", Assert.Single(profile.GetProperty("estimatedContextSizes").EnumerateObject()).Name);
    }

    [Fact]
    public async Task TheKey_IsInNoResponse_EvenWhenTheProviderRepeatsIt()
    {
        var url = _provider.Urls.First() + "/broken";
        var bodies = new List<string>();
        var id = Id(await CreateAsync(new { name = "Leaky", baseUrl = url, apiKey = Key }));
        foreach (var request in new[] { "GET /", "GET /profiles", "POST /models", "POST /test", $"POST /profiles/{id}/models", $"POST /profiles/{id}/test" })
        {
            var parts = request.Split(' ');
            using var message = new HttpRequestMessage(new HttpMethod(parts[0]), Root + parts[1]);
            if (parts[0] == "POST")
            {
                message.Content = JsonContent.Create(new { });
            }

            using var response = await _client.SendAsync(message);
            bodies.Add(await response.Content.ReadAsStringAsync());
        }

        Assert.All(bodies, body => Assert.DoesNotContain(Key, body));
        Assert.Contains(bodies, body => body.Contains("***"));
    }

    [Fact]
    public async Task ClaudeCode_ChecksItsPath_AndGivesTheDefaultAwayWhenTurnedOff()
    {
        Assert.Equal(HttpStatusCode.BadRequest, await StatusAsync(HttpMethod.Post, "/profiles", new { name = "C", kind = "claude-code", programPath = "claude" }));
        Assert.Equal(HttpStatusCode.BadRequest, await StatusAsync(HttpMethod.Post, "/profiles", new { name = "C", kind = "claude-code", baseUrl = "http://x/v1" }));
        Assert.Equal(HttpStatusCode.BadRequest, await StatusAsync(HttpMethod.Post, "/profiles", new { name = "C", kind = "claude-code", programPath = Path.Combine(_dir, "sh") }));

        var program = Path.Combine(_dir, OperatingSystem.IsWindows() ? "claude.exe" : "claude");
        File.WriteAllText(program, "");
        var claude = await CreateAsync(new { name = "Claude", kind = "claude-code", programPath = program, model = "opus" });
        var api = await CreateAsync(new { name = "Api", baseUrl = "http://x/v1" });
        Assert.Equal(program, Text(claude, "programPath"));
        Assert.True(claude.GetProperty("isDefault").GetBoolean());
        // The one-provider routes never show a Claude Code profile.
        Assert.Equal("http://x/v1", Text(await GetAsync("/"), "baseUrl"));

        var models = await SendAsync(HttpMethod.Post, $"/profiles/{Id(claude)}/models", null);
        Assert.Contains("opus", models.GetProperty("models").EnumerateArray().Select(m => m.GetString()));

        // Still editable after the program was removed, and an empty path goes back to the search.
        File.Delete(program);
        Assert.Equal("not_installed", Text(await GetAsync($"/profiles/{Id(claude)}/status"), "state"));
        await SendAsync(HttpMethod.Put, $"/profiles/{Id(claude)}", new { name = "Renamed", programPath = program });
        var cleared = await SendAsync(HttpMethod.Put, $"/profiles/{Id(claude)}", new { programPath = "" });
        Assert.Equal(JsonValueKind.Null, cleared.GetProperty("programPath").ValueKind);

        await SendAsync(HttpMethod.Put, $"/profiles/{Id(claude)}", new { enabled = false });
        var profiles = (await GetAsync("/profiles")).EnumerateArray().ToList();
        Assert.Equal([false, true], profiles.Select(p => p.GetProperty("isDefault").GetBoolean()));
        Assert.Equal(Id(api), Id(profiles[1]));
    }

    [Fact]
    public void TheApp_UsesTheRealProcess_BehindTheInterface()
    {
        Assert.IsType<ClaudeCodeProcess>(_app.Services.GetRequiredService<IClaudeCodeProcess>());
        Assert.NotNull(_app.Services.GetRequiredService<ClaudeCodeStatusReader>());
    }

    [Fact]
    public async Task AFailedSave_IsAnErrorForTheClient()
    {
        await CreateAsync(new { name = "One" });
        var file = Path.Combine(Environment.GetEnvironmentVariable("ELING_AGENT_DATA_DIR")!, "agent-providers.json");
        File.WriteAllText(file, "{ broken");

        Assert.Equal(HttpStatusCode.InternalServerError, await StatusAsync(HttpMethod.Post, "/profiles", new { name = "Two" }));
        Assert.Equal(HttpStatusCode.InternalServerError, await StatusAsync(HttpMethod.Put, "/", new { model = "x" }));
        Assert.Equal("{ broken", File.ReadAllText(file));

        // An empty list would tell the user to add a provider.
        using var response = await _client.GetAsync(Root + "/profiles");
        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Contains("Repair or remove", await response.Content.ReadAsStringAsync());
        File.Delete(file);
        Assert.Equal(0, (await GetAsync("/profiles")).GetArrayLength());
    }

    public async Task DisposeAsync()
    {
        _client.Dispose();
        await _app.DisposeAsync();
        await _provider.DisposeAsync();
        Directory.Delete(_dir, recursive: true);
    }

    private ProviderStore Store => _app.Services.GetRequiredService<ProviderStore>();

    private static string Id(JsonElement profile) => Text(profile, "id");

    private static string Text(JsonElement element, string property) => element.GetProperty(property).GetString()!;

    private Task<JsonElement> CreateAsync(object body) => SendAsync(HttpMethod.Post, "/profiles", body);

    private Task<JsonElement> GetAsync(string path) => SendAsync(HttpMethod.Get, path, null);

    private async Task<JsonElement> SendAsync(HttpMethod method, string path, object? body)
    {
        using var request = new HttpRequestMessage(method, Root + path) { Content = body is null ? null : JsonContent.Create(body) };
        using var response = await _client.SendAsync(request);
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, $"{method} {path}: {(int)response.StatusCode} {text}");
        return JsonDocument.Parse(text).RootElement;
    }

    private async Task<HttpStatusCode> StatusAsync(HttpMethod method, string path, object? body = null)
    {
        using var request = new HttpRequestMessage(method, Root + path) { Content = body is null ? null : JsonContent.Create(body) };
        using var response = await _client.SendAsync(request);
        return response.StatusCode;
    }

    private static int FreePort()
    {
        using var listener = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }
}
