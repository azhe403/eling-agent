using System.Net;
using System.Net.Http;
using System.Text.Json.Nodes;
using Eling.Desktop.Controls;
using Eling.Desktop.Models;
using Eling.Desktop.Services;
using Eling.Desktop.ViewModels;
using Microsoft.Extensions.Logging.Abstractions;

namespace Eling.Desktop.Tests;

/// <summary>The workspace choice the pages share: the tree with boxes and the drop-down for one.</summary>
[Collection(AvaloniaCollection.Name)]
public sealed class WorkspaceScopeViewModelTests : IDisposable
{
    private sealed class StubHandler : HttpMessageHandler
    {
        public List<string> Roots { get; } = ["/srv/alpha", "/srv/beta"];
        public List<string> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add($"{request.Method} {request.RequestUri!.PathAndQuery}");
            var data = request.RequestUri.AbsolutePath switch
            {
                "/api/coordinator/runtimes" => new JsonArray([.. Roots.Select(Runtime)]),
                "/api/coordinator/workspaces" => new JsonObject
                {
                    ["rows"] = new JsonArray(),
                    ["group"] = "repo",
                    ["nodes"] = new JsonArray(Node("all", null, Roots, [.. Roots.Select(root => Node(root, root, [root]))]))
                },
                _ => (JsonNode)new JsonObject { ["expanded"] = new JsonArray("all"), ["collapsed"] = new JsonArray() }
            };
            var envelope = new JsonObject { ["code"] = "ok", ["message"] = "ok", ["data"] = data };
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(envelope.ToJsonString()) });
        }

        private static JsonNode Runtime(string root) => new JsonObject
        {
            ["processId"] = 1,
            ["headScopeRoot"] = root,
            ["workspaceRoot"] = root,
            ["codebaseEnabled"] = true,
            ["dataDirectory"] = "d",
            ["startTime"] = "2026-12-01T00:00:00Z",
            ["mcpEnabled"] = true,
            ["mcpTransport"] = "stdio",
            ["lastHeartbeat"] = "2026-12-01T00:00:00Z",
            ["isAlive"] = true
        };

        private static JsonNode Node(string id, string? root, IEnumerable<string> roots, params JsonNode[] children) => new JsonObject
        {
            ["id"] = id,
            ["label"] = id,
            ["path"] = id,
            ["root"] = root,
            ["alive"] = true,
            ["roots"] = new JsonArray([.. roots.Select(item => (JsonNode)item)]),
            ["isRepository"] = false,
            ["isWorktree"] = false,
            ["children"] = new JsonArray(children)
        };
    }

    private readonly StubHandler _backend = new();
    private readonly WorkspaceScopeViewModel _scope;
    private int _changes;

    public WorkspaceScopeViewModelTests()
    {
        var api = new ElingApiClient(() => "http://127.0.0.1:1", NullLogger<ElingApiClient>.Instance)
        {
            HttpClientFactory = () => new HttpClient(_backend, disposeHandler: false) { BaseAddress = new Uri("http://127.0.0.1:1/") }
        };
        _scope = new WorkspaceScopeViewModel(api, new ElingInstance("local", "This PC", null), null, NullLogger.Instance);
        _scope.SelectionChanged += () => _changes++;
    }

    public void Dispose() => _scope.Dispose();

    [Fact]
    public async Task Load_TicksEverything_AndDoesNotReportAChange()
    {
        await _scope.LoadAsync();

        Assert.True(_scope.IsAllSelected);
        Assert.Equal(["/srv/alpha", "/srv/beta"], _scope.SelectedRoots);
        Assert.Equal(3, _scope.VisibleNodes.Count);
        Assert.Equal(0, _changes);
    }

    [Fact]
    public async Task Restore_BeforeTheFirstLoad_TicksTheRememberedOnesOnly()
    {
        _scope.Restore(isAll: false, ["/srv/beta"]);
        await _scope.LoadAsync();

        Assert.False(_scope.IsAllSelected);
        Assert.Equal(["/srv/beta"], _scope.SelectedRoots);
        Assert.Equal(0, _changes);
    }

    [Fact]
    public async Task Selection_SurvivesAReload_AndAnEndedWorkspaceLeaves()
    {
        await _scope.LoadAsync();
        _scope.SelectRoot("/srv/beta");
        _backend.Roots.Remove("/srv/alpha");
        _backend.Roots.Add("/srv/gamma");

        await _scope.LoadAsync();

        Assert.Equal(["/srv/beta", "/srv/gamma"], _scope.Workspaces.Select(workspace => workspace.Root));
        Assert.Equal(["/srv/beta"], _scope.SelectedRoots);
    }

    [Fact]
    public async Task Group_TicksAllBelowIt_AndReportsOneChange()
    {
        await _scope.LoadAsync();

        _scope.ToggleGroup(_scope.VisibleNodes[0]);

        Assert.Empty(_scope.Selected);
        Assert.False(_scope.IsAllSelected);
        Assert.Equal(1, _changes);

        _scope.SelectAll();
        Assert.True(_scope.IsAllSelected);
        Assert.Equal(2, _changes);
    }

    [Fact]
    public async Task Row_ClosesAndTellsTheBackend()
    {
        await _scope.LoadAsync();

        _scope.ToggleExpanded(_scope.VisibleNodes[0]);

        Assert.Single(_scope.VisibleNodes);
        Assert.Contains(_backend.Requests, request => !request.StartsWith("GET", StringComparison.Ordinal) && request.EndsWith("/workspaces/expanded", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Grouping_StartsWithRepo_AndAsksForTheTreeAgain()
    {
        await _scope.LoadAsync();
        Assert.Equal("Repo", _scope.Grouping.Selected.Text);

        _scope.Grouping.Choices[0].Choose();

        Assert.Contains("group=flat", _backend.Requests[^1], StringComparison.Ordinal);
    }

    [Fact]
    public void Select_FiltersByNameAndPath()
    {
        WorkspaceOption[] options = [new(null, "All workspaces"), new("/srv/alpha", "alpha"), new("/home/beta", "beta")];

        Assert.Equal(options, WorkspaceSelect.Match(options, " "));
        Assert.Equal(["alpha"], WorkspaceSelect.Match(options, "SRV").Select(option => option.Name));
        Assert.Equal(["beta"], WorkspaceSelect.Match(options, "bet").Select(option => option.Name));
        Assert.Empty(WorkspaceSelect.Match(options, "gamma"));
    }

    [Fact]
    public void Controls_ConstructFromTheirXaml()
    {
        Assert.NotNull(new WorkspaceScopePanel { DataContext = _scope });
        var select = new WorkspaceSelect { Options = [new WorkspaceOption("/srv/alpha", "alpha")] };
        select.Selected = select.Options.First();
        Assert.Equal("/srv/alpha", select.Selected.Root);
    }
}
