using System.Net;
using System.Net.Http;
using System.Text.Json.Nodes;
using Eling.Desktop.Formatting;
using Eling.Desktop.Models;
using Eling.Desktop.Services;
using Eling.Desktop.ViewModels;
using Eling.Desktop.Views;
using Microsoft.Extensions.Logging.Abstractions;

namespace Eling.Desktop.Tests;

/// <summary>The Commit Lease page: live rows, the workspace filter and the forced release.</summary>
[Collection(AvaloniaCollection.Name)]
public class CommitLeaseViewModelTests
{
    private sealed class StubHandler : HttpMessageHandler
    {
        private const string Runtimes = """
            [{"processId":1,"headScopeRoot":"/srv/alpha","workspaceRoot":"/srv/alpha/","codebaseEnabled":true,"dataDirectory":"d","startTime":"2026-12-01T00:00:00Z","mcpEnabled":true,"mcpTransport":"stdio","lastHeartbeat":"2026-12-01T00:00:00Z","isAlive":true},
             {"processId":2,"headScopeRoot":"/srv/beta","workspaceRoot":"/srv/beta","codebaseEnabled":true,"dataDirectory":"d","startTime":"2026-12-01T00:00:00Z","mcpEnabled":true,"mcpTransport":"stdio","lastHeartbeat":"2026-12-01T00:00:00Z","isAlive":true}]
            """;

        public string Snapshot { get; set; } = Leases(Lease("one", "/srv/alpha"), Lease("two", "/srv/beta"));
        public bool IsGone { get; set; }
        public List<string> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add($"{request.Method} {request.RequestUri!.PathAndQuery}");
            if (request.Method == HttpMethod.Post)
            {
                if (IsGone) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
                Snapshot = Leases(Lease("two", "/srv/beta"));
            }

            var data = request.RequestUri.AbsolutePath == "/api/coordinator/runtimes" ? Runtimes : Snapshot;
            var envelope = new JsonObject { ["code"] = "ok", ["message"] = "ok", ["data"] = JsonNode.Parse(data) };
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(envelope.ToJsonString()) });
        }
    }

    private readonly StubHandler _backend = new();
    private readonly CommitLeaseViewModel _page;

    public CommitLeaseViewModelTests()
    {
        var api = new ElingApiClient(() => "http://127.0.0.1:1", NullLogger<ElingApiClient>.Instance)
        {
            HttpClientFactory = () => new HttpClient(_backend, disposeHandler: false) { BaseAddress = new Uri("http://127.0.0.1:1/") }
        };
        _page = new CommitLeaseViewModel(
            api,
            new ElingInstance("local", "This PC", null),
            new DesktopSettingsStore(NullLogger<DesktopSettingsStore>.Instance),
            NullLogger<CommitLeaseViewModel>.Instance);
    }

    private static JsonObject Lease(string id, string checkout, double age = 60) => new()
    {
        ["lease_id"] = id,
        ["caller_id"] = "some-session",
        ["branch"] = "main",
        ["since"] = "2026-12-27T01:00:00+00:00",
        ["last_heartbeat"] = "2026-12-27T01:00:30+00:00",
        ["lease_age_seconds"] = age,
        ["ttl_seconds"] = 300,
        ["paths"] = new JsonArray("a.cs"),
        ["description"] = "A commit",
        ["checkout"] = checkout
    };

    private static string Leases(params JsonObject[] active) => new JsonObject
    {
        ["checkout"] = null,
        ["branch"] = null,
        ["commit_leases"] = new JsonArray([.. active]),
        ["recently_released"] = new JsonArray(new JsonObject
        {
            ["lease_id"] = "old",
            ["caller_id"] = "some-session",
            ["branch"] = null,
            ["since"] = "2026-12-27T00:00:00+00:00",
            ["released_at"] = "2026-12-27T00:01:30+00:00",
            ["release_reason"] = "forced",
            ["description"] = null,
            ["paths"] = null,
            ["checkout"] = "/srv/alpha"
        })
    }.ToJsonString();

    [Fact]
    public async Task Load_ShowsBothLists()
    {
        await _page.LoadAsync();

        Assert.Equal(["alpha", "beta"], _page.Active.Select(row => row.Workspace));
        var released = Assert.Single(_page.Released);
        Assert.Equal("forced", released.Reason);
        Assert.Equal("Held 1m 30s", released.HeldText);
        Assert.True(released.IsForced);
        Assert.Contains("scope=all", Assert.Single(_backend.Requests));
    }

    [Fact]
    public void Event_KeepsTheRowThatIsOpen_AndCountsFromTheBackendsAge()
    {
        _page.OnEvent("connected");
        _page.OnEvent(Leases(Lease("one", "/srv/alpha", age: 60)));
        var row = Assert.Single(_page.Active);
        _page.AskRelease(row);

        _page.OnEvent(Leases(Lease("two", "/srv/beta"), Lease("one", "/srv/alpha", age: 100)));
        _page.Tick(20);

        Assert.Same(row, _page.Active[1]);
        Assert.Same(row, _page.OpenRow);
        Assert.True(_page.IsReleaseAsked);
        Assert.Equal("3m 0s left", row.LeftText);
        Assert.Equal("Age 2m 0s", row.AgeText);
        Assert.Equal("Heartbeat 1m ago", row.HeartbeatText);
        Assert.Equal("3m 0s remaining of 5m 0s", row.Details.Single(detail => detail.Label == "TTL").Value);

        _page.Tick(200);
        Assert.True(row.IsExpired);
    }

    [Fact]
    public void UnreadableEvent_LeavesThePageAsItIs()
    {
        _page.OnEvent(Leases(Lease("one", "/srv/alpha")));

        _page.OnEvent("{ broken");

        Assert.Single(_page.Active);
    }

    [Fact]
    public async Task Filter_ShowsOneWorkspace_AndStaysWhenItsLeasesEnd()
    {
        await _page.OpenAsync();
        _page.Scope.SelectRoot("/srv/alpha/");
        Assert.Equal("one", Assert.Single(_page.Active).LeaseId);

        _page.OnEvent(Leases(Lease("two", "/srv/beta")));

        Assert.Equal("alpha", _page.Scope.SummaryText);
        Assert.Empty(_page.Active);
        Assert.True(_page.IsActiveEmpty);
    }

    [Fact]
    public async Task Release_NamesTheCheckout_AndShowsTheNewState()
    {
        await _page.LoadAsync();

        _page.AskRelease(_page.Active[0]);
        await _page.ReleaseAsync();

        Assert.Contains("POST /api/commit-lease/one/release?checkout=%2Fsrv%2Falpha", _backend.Requests);
        Assert.Equal("two", Assert.Single(_page.Active).LeaseId);
        Assert.False(_page.Message.IsError);
    }

    [Fact]
    public async Task Details_CloseWhenTheLeaseIsNoLongerListed_AndNeverRelease()
    {
        await _page.LoadAsync();
        _page.Open(_page.Active[0]);
        await _page.ReleaseAsync();
        Assert.True(_page.IsOpen);

        _page.OnEvent(Leases(Lease("two", "/srv/beta")));

        Assert.False(_page.IsOpen);
        Assert.DoesNotContain(_backend.Requests, request => request.StartsWith("POST", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Release_OfALeaseThatIsGone_IsNotAnError()
    {
        await _page.LoadAsync();
        _backend.IsGone = true;
        _backend.Snapshot = Leases();

        _page.AskRelease(_page.Active[0]);
        await _page.ReleaseAsync();

        Assert.Empty(_page.Active);
        Assert.False(_page.Message.IsError);
        Assert.Contains("already gone", _page.Message.Text);
    }

    [Theory]
    [InlineData(-5, "0s")]
    [InlineData(59.9, "59s")]
    [InlineData(3_660, "1h 1m")]
    [InlineData(90_000, "1d 1h")]
    public void Duration_UsesTheTwoLargestUnits(double seconds, string expected) =>
        Assert.Equal(expected, LeaseText.Duration(seconds));

    [Fact]
    public void View_ConstructsFromItsXaml() => Assert.NotNull(new CommitLeaseView { DataContext = _page });
}
