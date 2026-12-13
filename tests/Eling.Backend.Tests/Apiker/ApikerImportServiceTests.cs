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
    public void Bind_SecondImport_ReplacesBindingAndKeepsRequestIds()
    {
        ApikerImportService.Bind(Spec("spec-a"), SpecWith("ping"), Store);
        var originalId = Assert.Single(Store.GetSnapshot().Requests).Id;

        var applied = ApikerImportService.Bind(
            Spec("spec-b", url: "https://other.example.com/openapi.json"), SpecWith("ping"), Store);

        Assert.Equal("spec-a", applied.Id);
        Assert.Equal("https://other.example.com/openapi.json", Assert.Single(Store.GetSnapshot().SpecSources).Url);
        var request = Assert.Single(Store.GetSnapshot().Requests);
        Assert.Equal(originalId, request.Id);
        Assert.Equal("ping", request.Name);
    }

    [Fact]
    public void Bind_ModuleWithDuplicatedBindings_CollapsesToOneSet()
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

        Assert.Single(Store.GetSnapshot().SpecSources);
        var request = Assert.Single(Store.GetSnapshot().Requests);
        Assert.Equal("req-a", request.Id);
        Assert.Equal("ping", request.Name);
    }

    [Fact]
    public void Bind_UrlOverScheduledBinding_KeepsSchedule_FileDropsIt()
    {
        Store.Update(current => current with
        {
            SpecSources = [Spec("spec-a") with { ScheduleEnabled = true, IntervalMinutes = 120, NextRunAt = Stamp }],
        });

        var url = ApikerImportService.Bind(Spec("spec-b"), SpecWith("ping"), Store);
        Assert.True(url.ScheduleEnabled);
        Assert.Equal(120, url.IntervalMinutes);

        var file = ApikerImportService.Bind(Spec("spec-c", "file", null), SpecWith("ping"), Store);
        Assert.False(file.ScheduleEnabled);
        Assert.Null(file.NextRunAt);
    }

    [Fact]
    public async Task Refresh_AddsAndRemovesOperations_LeavesManualRequestsAlone()
    {
        ApikerImportService.Bind(Spec("spec-a"), SpecWith("keep", "gone"), Store);
        var keepId = Store.GetSnapshot().Requests.Single(r => r.Name == "keep").Id;
        Store.Update(current => current with
        {
            Requests = [.. current.Requests, new ApikerRequest("manual", "m1", "fresh", [], "manual", null, null, Stamp, Stamp)],
        });

        var result = await ApikerImportService.RefreshAsync(
            Store.GetSnapshot().SpecSources[0], Store, null, NullLogger.Instance,
            Client(HttpStatusCode.OK, SpecWith("keep", "fresh")));

        Assert.Null(result.Error);
        var requests = Store.GetSnapshot().Requests;
        Assert.Equal(["fresh", "fresh-2", "keep"], requests.Select(r => r.Name).Order());
        Assert.Equal(keepId, requests.Single(r => r.Name == "keep").Id);
        Assert.Equal("manual", requests.Single(r => r.Name == "fresh").Id);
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
    public async Task Refresh_ReboundDuringFetch_DiscardsStaleDocument()
    {
        ApikerImportService.Bind(Spec("spec-a"), SpecWith("old"), Store);
        var before = Store.GetSnapshot().SpecSources[0];

        var result = await ApikerImportService.RefreshAsync(before, Store, null, NullLogger.Instance,
            Client(HttpStatusCode.OK, SpecWith("stale"), () => ApikerImportService.Bind(
                Spec("spec-b", url: "https://other.example.com/openapi.json"), SpecWith("new"), Store)));

        Assert.NotNull(result.Error);
        Assert.Equal("new", Assert.Single(Store.GetSnapshot().Requests).Name);
        Assert.Equal("ok", Assert.Single(Store.GetSnapshot().SpecSources).LastStatus);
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
}
