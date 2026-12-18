using System.Net;
using Eling.Backend.Apiker;
using Eling.Core.Apiker;
using Eling.Core.Logging;
using Eling.Core.Scope;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Eling.Backend.Tests.Apiker;

public sealed class ApikerImportServiceTests : IDisposable
{
    private const string SpecUrl = "https://specs.example.com/openapi.json";

    private readonly string _root = Path.Combine(Path.GetTempPath(), "eling-apikerimport-" + Guid.NewGuid().ToString("N"));
    private static readonly DateTimeOffset Stamp = DateTimeOffset.Parse("2026-12-01T00:00:00Z");
    private JsonApikerStore? _jsonApikerStore;

    private JsonApikerStore Store
    {
        get
        {
            if (_jsonApikerStore is not null) return _jsonApikerStore;
            Directory.CreateDirectory(_root);
            _jsonApikerStore = new JsonApikerStore(new UserScope(_root), NullLogger<JsonApikerStore>.Instance);
            _jsonApikerStore.Update(current => current with
            {
                Modules = [new ApikerModule("m1", "Verify module", null, null, 0, Stamp, Stamp)],
            });
            return _jsonApikerStore;
        }
    }

    private static string SpecWith(params string[] operations)
    {
        var paths = string.Join(',', operations.Select(o =>
            $$"""
            "/{{o}}": { "get": { "operationId": "{{o}}" } }
            """));
        return $$"""
            { "openapi": "3.0.3", "info": { "title": "Verify API", "version": "1.0.0" }, "paths": { {{paths}} } }
            """;
    }

    private static ApikerSpecSource Spec(string id, string kind = "url", string? url = SpecUrl) => new(
        id, "m1", kind, url, null, "payload",
        null, null, 0, false, null, null, null, null, null,
        Stamp, Stamp);

    private static HttpClient Client(HttpStatusCode status, string body = "", Action? onSend = null)
        => new(new StubHandler(status, body, onSend));

    [Fact]
    public void Bind_FirstImport_AddsSpecAndGeneratedRequests()
    {
        var applied = ApikerImportService.Bind(Spec("spec-new"), SpecWith("ping"), Store);

        Assert.Equal("spec-new", applied.Id);
        Assert.Equal(1, applied.OperationCount);
        Assert.Single(Store.GetSnapshot().SpecSources);
        var request = Assert.Single(Store.GetSnapshot().Requests);
        Assert.Equal("ping", request.Name);
        Assert.Equal("spec-new", request.SpecSourceId);
        Assert.Equal("/ping", Assert.Single(request.Steps).PathOrUrl);
    }

    [Fact]
    public void Bind_SecondImport_AppendsSource_AndKeepsRequestIds()
    {
        ApikerImportService.Bind(Spec("spec-a"), SpecWith("ping"), Store);
        var originalId = Assert.Single(Store.GetSnapshot().Requests).Id;

        var applied = ApikerImportService.Bind(
            Spec("spec-b", url: "https://other.example.com/openapi.json"), SpecWith("ping"), Store);

        Assert.Equal("spec-b", applied.Id);
        Assert.Equal(1, applied.SortOrder);
        Assert.Equal(2, Store.GetSnapshot().SpecSources.Count);
        var request = Assert.Single(Store.GetSnapshot().Requests);
        Assert.Equal(originalId, request.Id);
        Assert.Equal("spec-b", request.SpecSourceId);
        Assert.Equal("ping", request.Name);
    }

    [Fact]
    public void Bind_ModuleWithDuplicatedGeneratedRequests_CollapsesToOneSet()
    {
        Store.Update(current => current with
        {
            SpecSources = [Spec("spec-a"), Spec("spec-b")],
            Requests =
            [
                Generated("req-a", "ping", "spec-a"),
                Generated("req-b", "ping-2", "spec-b"),
            ],
        });

        ApikerImportService.Bind(Spec("spec-c"), SpecWith("ping"), Store);

        Assert.Equal(3, Store.GetSnapshot().SpecSources.Count);
        var request = Assert.Single(Store.GetSnapshot().Requests);
        Assert.Equal("req-a", request.Id);
        Assert.Equal("ping", request.Name);
    }

    [Fact]
    public void Bind_LeavesTheOtherSourcesScheduleUntouched()
    {
        Store.Update(current => current with
        {
            SpecSources = [Spec("spec-a") with { ScheduleEnabled = true, IntervalMinutes = 120, NextRunAt = Stamp }],
        });

        ApikerImportService.Bind(Spec("spec-b"), SpecWith("ping"), Store);

        var kept = Store.GetSnapshot().SpecSources.Single(s => s.Id == "spec-a");
        Assert.True(kept.ScheduleEnabled);
        Assert.Equal(120, kept.IntervalMinutes);
        Assert.Equal(Stamp, kept.NextRunAt);
    }

    [Fact]
    public async Task Refresh_WithoutRemoval_KeepsOperationsThatLeftTheDocument()
    {
        ApikerImportService.Bind(Spec("spec-a"), SpecWith("keep", "gone"), Store);

        var result = await ApikerImportService.RefreshAsync(
            Store.GetSnapshot().SpecSources[0], Store, null, NullLogger.Instance,
            Client(HttpStatusCode.OK, SpecWith("keep")));

        Assert.Null(result.Error);
        Assert.Equal(0, result.Removed);
        Assert.Equal(["gone", "keep"], Store.GetSnapshot().Requests.Select(r => r.Name).Order());
    }

    [Fact]
    public async Task Refresh_WithRemoval_DropsOnlyThatSourcesMissingRequests_AndLeavesManualRequestsAlone()
    {
        ApikerImportService.Bind(Spec("spec-a"), SpecWith("keep", "gone"), Store);
        var keepId = Store.GetSnapshot().Requests.Single(r => r.Name == "keep").Id;
        Store.Update(current => current with
        {
            Requests = [.. current.Requests, new ApikerRequest("manual", "m1", "fresh",
                [new ApikerHttpStep("http", "GET", "/manual", [], null)], "manual", null, null, Stamp, Stamp)],
        });

        var result = await ApikerImportService.RefreshAsync(
            Store.GetSnapshot().SpecSources[0], Store, null, NullLogger.Instance,
            Client(HttpStatusCode.OK, SpecWith("keep", "fresh")), removeMissing: true);

        Assert.Null(result.Error);
        Assert.Equal(1, result.Removed);
        var requests = Store.GetSnapshot().Requests;
        Assert.Equal(["fresh", "fresh-2", "keep"], requests.Select(r => r.Name).Order());
        Assert.Equal(keepId, requests.Single(r => r.Name == "keep").Id);
        Assert.Equal("manual", requests.Single(r => r.Name == "fresh").Id);
    }

    [Fact]
    public async Task Refresh_WithRemoval_LeavesAnotherSourcesRequestsAlone()
    {
        Store.Update(current => current with { SpecSources = [Spec("spec-a"), Spec("spec-b")] });
        ApikerImportService.Bind(Spec("spec-a"), SpecWith("shared", "old-a"), Store);
        ApikerImportService.Bind(Spec("spec-b") with { SortOrder = 1 }, SpecWith("shared", "old-b"), Store);

        var result = await ApikerImportService.RefreshAsync(
            Store.GetSnapshot().SpecSources.Single(s => s.Id == "spec-b"), Store, null, NullLogger.Instance,
            Client(HttpStatusCode.OK, SpecWith("shared")), removeMissing: true);

        Assert.Equal(1, result.Removed);
        var requests = Store.GetSnapshot().Requests;
        Assert.Contains(requests, r => r.Name == "old-a" && r.SpecSourceId == "spec-a");
        Assert.DoesNotContain(requests, r => r.Name == "old-b");
        Assert.Contains(requests, r => r.Name == "shared");
    }

    [Fact]
    public async Task Refresh_FetchFails_KeepsDataAndRecordsReason()
    {
        ApikerImportService.Bind(Spec("spec-a"), SpecWith("ping"), Store);

        var result = await ApikerImportService.RefreshAsync(
            Store.GetSnapshot().SpecSources[0], Store, null, NullLogger.Instance, Client(HttpStatusCode.NotFound));

        Assert.Contains("404", result.Error);
        Assert.Single(Store.GetSnapshot().Requests);
        var spec = Assert.Single(Store.GetSnapshot().SpecSources);
        Assert.Equal("error", spec.LastStatus);
        Assert.Contains("404", spec.LastError);
    }

    [Fact]
    public async Task Refresh_Failure_CountsConsecutiveFailures()
    {
        ApikerImportService.Bind(Spec("spec-a"), SpecWith("ping"), Store);

        await ApikerImportService.RefreshAsync(
            Store.GetSnapshot().SpecSources[0], Store, null, NullLogger.Instance, Client(HttpStatusCode.NotFound));
        await ApikerImportService.RefreshAsync(
            Store.GetSnapshot().SpecSources[0], Store, null, NullLogger.Instance, Client(HttpStatusCode.NotFound));

        Assert.Equal(2, Assert.Single(Store.GetSnapshot().SpecSources).ConsecutiveFailures);
    }

    [Fact]
    public async Task Refresh_Success_ResetsConsecutiveFailures()
    {
        ApikerImportService.Bind(Spec("spec-a"), SpecWith("ping"), Store);
        Store.Update(current => current with
        {
            SpecSources = [current.SpecSources[0] with { ConsecutiveFailures = 3 }],
        });

        await ApikerImportService.RefreshAsync(
            Store.GetSnapshot().SpecSources[0], Store, null, NullLogger.Instance,
            Client(HttpStatusCode.OK, SpecWith("ping")));

        Assert.Equal(0, Assert.Single(Store.GetSnapshot().SpecSources).ConsecutiveFailures);
    }

    [Fact]
    public async Task Refresh_RepeatedFailures_WarnOncePerWindow()
    {
        ApikerImportService.Bind(Spec("spec-a"), SpecWith("ping"), Store);
        var logger = new LevelLogger();
        var limit = new RepeatLogLimiter(new FixedClock(DateTimeOffset.UtcNow), TimeSpan.FromHours(1));

        for (var i = 0; i < 3; i++)
        {
            await ApikerImportService.RefreshAsync(
                Store.GetSnapshot().SpecSources[0], Store, null, logger, Client(HttpStatusCode.NotFound), limit);
        }

        Assert.Single(logger.Entries, e => e.Level == LogLevel.Warning);
        Assert.Equal(2, logger.Entries.Count(e => e.Level == LogLevel.Debug));
    }

    [Fact]
    public async Task Refresh_DocumentNotOpenApi_KeepsDataAndRecordsReason()
    {
        ApikerImportService.Bind(Spec("spec-a"), SpecWith("ping"), Store);

        var result = await ApikerImportService.RefreshAsync(
            Store.GetSnapshot().SpecSources[0], Store, null, NullLogger.Instance,
            Client(HttpStatusCode.OK, """{ "swagger": "1.2" }"""));

        Assert.Contains("unsupported_version", result.Error);
        Assert.Single(Store.GetSnapshot().Requests);
    }

    [Fact]
    public async Task Refresh_WithHostPolicy_BlockedHostIsNotFetched()
    {
        ApikerImportService.Bind(Spec("spec-a"), SpecWith("ping"), Store);
        var policy = ApikerHostPolicy.FromConfig(
            new ApikerConfig(30, 262144, 5, true, [], [], Stamp));
        var sent = false;

        var result = await ApikerImportService.RefreshAsync(
            Store.GetSnapshot().SpecSources[0], Store, policy, NullLogger.Instance,
            Client(HttpStatusCode.OK, SpecWith("ping"), () => sent = true));

        Assert.False(sent);
        Assert.Contains("host", result.Error);
    }

    [Fact]
    public async Task Refresh_ScheduleChangedDuringFetch_IsNotOverwritten()
    {
        ApikerImportService.Bind(Spec("spec-a"), SpecWith("ping"), Store);
        var before = Store.GetSnapshot().SpecSources[0];

        await ApikerImportService.RefreshAsync(before, Store, null, NullLogger.Instance,
            Client(HttpStatusCode.OK, SpecWith("ping"), () => Store.Update(current => current with
            {
                SpecSources = [current.SpecSources[0] with { ScheduleEnabled = true, IntervalMinutes = 90 }],
            })));

        var after = Assert.Single(Store.GetSnapshot().SpecSources);
        Assert.True(after.ScheduleEnabled);
        Assert.Equal(90, after.IntervalMinutes);
    }

    [Fact]
    public async Task Refresh_SourceRemovedDuringFetch_DiscardsStaleDocument()
    {
        ApikerImportService.Bind(Spec("spec-a"), SpecWith("old"), Store);
        var before = Store.GetSnapshot().SpecSources[0];

        var result = await ApikerImportService.RefreshAsync(before, Store, null, NullLogger.Instance,
            Client(HttpStatusCode.OK, SpecWith("stale"), () => ApikerImportService.Delete(Store, "spec-a")));

        Assert.NotNull(result.Error);
        Assert.Equal("old", Assert.Single(Store.GetSnapshot().Requests).Name);
    }

    [Fact]
    public async Task Resolve_FirstSourceWins_AndTheRestAreSkipped()
    {
        Store.Update(current => current with
        {
            SpecSources =
            [
                Spec("spec-a") with { SortOrder = 0 },
                Spec("spec-b", url: "https://second.example.com/openapi.json") with { SortOrder = 1 },
            ],
        });
        var requested = new List<string>();
        var client = new HttpClient(new RoutingHandler(new()
        {
            ["specs.example.com"] = (HttpStatusCode.OK, SpecWith("first")),
            ["second.example.com"] = (HttpStatusCode.OK, SpecWith("second")),
        }, requested));

        var result = await ApikerImportService.ResolveAsync("m1", Store, null, NullLogger.Instance, client);

        Assert.Equal("spec-a", result.Spec!.Id);
        Assert.Equal("first", Assert.Single(Store.GetSnapshot().Requests).Name);
        Assert.Equal(["specs.example.com"], requested);
        var sources = ApikerImportService.OrderedSources(Store.GetSnapshot(), "m1");
        Assert.Equal("ok", sources[0].LastStatus);
        Assert.Equal("skipped", sources[1].LastStatus);
    }

    [Fact]
    public async Task Resolve_FirstSourceFails_FallsBackToTheNext()
    {
        Store.Update(current => current with
        {
            SpecSources =
            [
                Spec("spec-a") with { SortOrder = 0 },
                Spec("spec-b", url: "https://second.example.com/openapi.json") with { SortOrder = 1 },
            ],
        });
        var client = new HttpClient(new RoutingHandler(new()
        {
            ["specs.example.com"] = (HttpStatusCode.InternalServerError, ""),
            ["second.example.com"] = (HttpStatusCode.OK, SpecWith("second")),
        }, []));

        var result = await ApikerImportService.ResolveAsync("m1", Store, null, NullLogger.Instance, client);

        Assert.Equal("spec-b", result.Spec!.Id);
        Assert.Equal("second", Assert.Single(Store.GetSnapshot().Requests).Name);
        var sources = ApikerImportService.OrderedSources(Store.GetSnapshot(), "m1");
        Assert.Equal("error", sources[0].LastStatus);
        Assert.Contains("500", sources[0].LastError);
        Assert.Equal("ok", sources[1].LastStatus);
    }

    [Fact]
    public async Task Resolve_AllFail_KeepsRequestsAndRecordsEveryError()
    {
        ApikerImportService.Bind(Spec("spec-a"), SpecWith("ping"), Store);
        Store.Update(current => current with
        {
            SpecSources =
            [
                current.SpecSources[0] with { SortOrder = 0 },
                Spec("spec-b", url: "https://second.example.com/openapi.json") with { SortOrder = 1 },
            ],
        });
        var client = new HttpClient(new RoutingHandler(new(), []));

        var result = await ApikerImportService.ResolveAsync("m1", Store, null, NullLogger.Instance, client);

        Assert.Null(result.Spec);
        Assert.Contains("404", result.Error);
        Assert.Equal("ping", Assert.Single(Store.GetSnapshot().Requests).Name);
        Assert.All(Store.GetSnapshot().SpecSources, s => Assert.Equal("error", s.LastStatus));
    }

    [Fact]
    public async Task Resolve_FileSource_IsSkipped_AndTheUrlBelowIsTried()
    {
        Store.Update(current => current with
        {
            SpecSources =
            [
                Spec("spec-file", "file", null) with { SortOrder = 0 },
                Spec("spec-url") with { SortOrder = 1 },
            ],
        });
        var client = new HttpClient(new RoutingHandler(new()
        {
            ["specs.example.com"] = (HttpStatusCode.OK, SpecWith("from-url")),
        }, []));

        var result = await ApikerImportService.ResolveAsync("m1", Store, null, NullLogger.Instance, client);

        Assert.Equal("spec-url", result.Spec!.Id);
        var sources = ApikerImportService.OrderedSources(Store.GetSnapshot(), "m1");
        Assert.Equal("skipped", sources[0].LastStatus);
        Assert.Contains("file", sources[0].LastError);
        Assert.Equal("ok", sources[1].LastStatus);
    }

    [Fact]
    public void Reorder_ValidatesTheIdSet_AndSetsTheOrder()
    {
        Store.Update(current => current with { SpecSources = [Spec("spec-a"), Spec("spec-b")] });

        Assert.Throws<InvalidOperationException>(() => ApikerImportService.Reorder(Store, "m1", ["spec-a"]));
        Assert.Throws<InvalidOperationException>(() => ApikerImportService.Reorder(Store, "m1", ["spec-a", "spec-x"]));
        Assert.Throws<InvalidOperationException>(() => ApikerImportService.Reorder(Store, "m1", ["spec-a", "spec-a"]));

        ApikerImportService.Reorder(Store, "m1", ["spec-b", "spec-a"]);

        Assert.Equal(["spec-b", "spec-a"], ApikerImportService.OrderedSources(Store.GetSnapshot(), "m1").Select(s => s.Id));
    }

    [Fact]
    public void Delete_RemovesOnlyThatSource()
    {
        Store.Update(current => current with { SpecSources = [Spec("spec-a"), Spec("spec-b")] });

        Assert.True(ApikerImportService.Delete(Store, "spec-a"));
        Assert.Equal(["spec-b"], Store.GetSnapshot().SpecSources.Select(s => s.Id));
        Assert.False(ApikerImportService.Delete(Store, "spec-a"));
    }

    [Fact]
    public void Bind_Again_UpdatesFolderAndKeepsRequestId()
    {
        ApikerImportService.Bind(Spec("spec-a"), Tagged("Old"), Store);
        var originalId = Assert.Single(Store.GetSnapshot().Requests).Id;

        ApikerImportService.Bind(Spec("spec-a"), Tagged("New/Nested"), Store);

        var request = Assert.Single(Store.GetSnapshot().Requests);
        Assert.Equal(originalId, request.Id);
        Assert.Equal("New/Nested", request.Folder);
    }

    [Fact]
    public void Bind_OperationIdWithMethodPrefix_StoresTheNameWithoutIt()
    {
        ApikerImportService.Bind(Spec("spec-a"), SpecWith("GET /ping"), Store);

        var request = Assert.Single(Store.GetSnapshot().Requests);
        Assert.Equal("/ping", request.Name);
        Assert.Equal("GET /ping", request.OperationId);
    }

    [Fact]
    public void Reimport_StripsTheMethodFromTheName_AndKeepsTheRequestId()
    {
        ApikerImportService.Bind(Spec("spec-a"), SpecWith("GET /ping"), Store);
        var originalId = Assert.Single(Store.GetSnapshot().Requests).Id;

        ApikerImportService.Bind(Spec("spec-a"), SpecWith("GET /ping"), Store);

        var request = Assert.Single(Store.GetSnapshot().Requests);
        Assert.Equal(originalId, request.Id);
        Assert.Equal("/ping", request.Name);
    }

    private static string Tagged(string tag) => $$"""
        { "openapi": "3.0.3", "paths": { "/ping": { "get": { "operationId": "ping", "tags": ["{{tag}}"] } } } }
        """;

    private static ApikerRequest Generated(string id, string name, string specId) => new(
        id, "m1", name, [new ApikerHttpStep("http", "GET", "/ping", [], null)],
        "openapi", specId, "ping", Stamp, Stamp);

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    private sealed class LevelLogger : ILogger
    {
        public List<(LogLevel Level, string Message)> Entries { get; } = [];

        public IDisposable BeginScope<TState>(TState state) where TState : notnull => Scope.Instance;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
            => Entries.Add((logLevel, formatter(state, exception)));

        private sealed class Scope : IDisposable
        {
            public static readonly Scope Instance = new();
            public void Dispose() { }
        }
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class StubHandler(HttpStatusCode status, string body, Action? onSend) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            onSend?.Invoke();
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body) });
        }
    }

    // Answers per host, so a chain test can watch which source was tried.
    private sealed class RoutingHandler(
        Dictionary<string, (HttpStatusCode Status, string Body)> byHost,
        List<string> requested) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var host = request.RequestUri!.Host;
            requested.Add(host);
            var (status, body) = byHost.TryGetValue(host, out var answer) ? answer : (HttpStatusCode.NotFound, "");
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body) });
        }
    }
}
