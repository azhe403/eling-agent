using Eling.Desktop.ViewModels;

namespace Eling.Desktop.Tests;

/// <summary>The home page: its numbers, a route that fails and the live reload.</summary>
[Collection(AvaloniaCollection.Name)]
public class HomeViewModelTests
{
    private readonly PageTestBackend _backend = new();
    private readonly HomeViewModel _page;

    public HomeViewModelTests()
    {
        _backend.Answers["GET /api/stats/memories"] = """{"total":3,"byType":{"Fact":2,"Note":1}}""";
        _backend.Answers["GET /api/coordinator/runtimes"] = """
            [{"processId":1,"headScopeRoot":"/srv/alpha","workspaceRoot":"/srv/alpha","codebaseEnabled":true,"dataDirectory":"d","startTime":"2026-12-01T00:00:00Z","mcpEnabled":true,"mcpTransport":"stdio","lastHeartbeat":"2026-12-01T00:00:00Z","isAlive":true,"memoryBytes":2097152,"cpuPercent":1.5}]
            """;
        _backend.Answers["GET /api/coordinator/projects/codebase-statuses"] = "[]";
        _backend.Answers["GET /api/tools"] = """[{"name":"a","enabled":true,"isProtected":false},{"name":"b","enabled":false,"isProtected":false}]""";
        _page = new HomeViewModel(_backend.Api(), TimeSpan.Zero);
    }

    [Fact]
    public async Task Load_ShowsTheNumbers()
    {
        await _page.LoadAsync();

        Assert.Equal(["3", "1", "0"], _page.Vitals.Take(3).Select(vital => vital.Value));
        Assert.Equal("2 fact · 1 note", _page.Vitals[0].Detail);
        Assert.Equal("2.0 MB", _page.Vitals[5].Value);
        Assert.Equal("alpha", Assert.Single(_page.Workspaces).Title);
        Assert.Equal("1 enabled · 1 disabled", _page.Platform[3].Meta);
    }

    [Fact]
    public async Task Load_FailedRoute_LeavesTheOtherCards()
    {
        await _page.LoadAsync();

        Assert.Equal("—", _page.Vitals[3].Value);
        Assert.NotEmpty(_page.Vitals[3].Detail);
        Assert.NotEmpty(_page.MemoriesEmptyText);
    }

    [Fact]
    public async Task LiveEvents_ReloadOnlyWhileShown()
    {
        await _page.ScheduleReloadAsync();
        Assert.Empty(_backend.Requests);

        _page.SetShown(true);
        await _page.ScheduleReloadAsync();
        Assert.True(_page.IsLoaded);
    }
}
