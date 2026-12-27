using System.Net;
using System.Net.Http;
using System.Text.Json.Nodes;
using Eling.Desktop.Formatting;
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

            var envelope = new JsonObject { ["code"] = "ok", ["message"] = "ok", ["data"] = JsonNode.Parse(Snapshot) };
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
        _page = new CommitLeaseViewModel(api, NullLogger<CommitLeaseViewModel>.Instance);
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
        Assert.Contains("held for 1m 30s", released.TimesText);
        Assert.Contains("scope=all", Assert.Single(_backend.Requests));
    }

    [Fact]
    public void Event_KeepsTheRowThatIsOpen_AndCountsFromTheBackendsAge()
    {
        _page.OnEvent("connected");
        _page.OnEvent(Leases(Lease("one", "/srv/alpha", age: 60)));
        var row = Assert.Single(_page.Active);
        row.ToggleOpen();
        row.AskRelease();

        _page.OnEvent(Leases(Lease("two", "/srv/beta"), Lease("one", "/srv/alpha", age: 100)));
        _page.Tick(20);

        Assert.Same(row, _page.Active[1]);
        Assert.True(row.IsOpen);
        Assert.True(row.IsReleaseAsked);
        Assert.Equal("3m 0s left", row.LeftText);
        Assert.Contains("Held for 2m 0s of 5m 0s, last sign of life 1m 30s ago", row.TimesText);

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
        await _page.LoadAsync();
        _page.SelectedWorkspace = _page.Workspaces.Single(option => option.Name == "alpha");
        Assert.Equal("one", Assert.Single(_page.Active).LeaseId);

        _page.OnEvent(Leases(Lease("two", "/srv/beta")));

        Assert.Equal("alpha", _page.SelectedWorkspace.Name);
        Assert.Empty(_page.Active);
        Assert.True(_page.IsActiveEmpty);
    }

    [Fact]
    public async Task Release_NamesTheCheckout_AndShowsTheNewState()
    {
        await _page.LoadAsync();

        await _page.ReleaseAsync(_page.Active[0]);

        Assert.Contains("POST /api/commit-lease/one/release?checkout=%2Fsrv%2Falpha", _backend.Requests);
        Assert.Equal("two", Assert.Single(_page.Active).LeaseId);
        Assert.False(_page.Message.IsError);
    }

    [Fact]
    public async Task Release_OfALeaseThatIsGone_IsNotAnError()
    {
        await _page.LoadAsync();
        _backend.IsGone = true;
        _backend.Snapshot = Leases();

        await _page.ReleaseAsync(_page.Active[0]);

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
