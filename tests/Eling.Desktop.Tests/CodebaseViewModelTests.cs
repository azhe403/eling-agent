using System.Net;
using System.Net.Http;
using System.Reactive.Linq;
using System.Reactive.Threading.Tasks;
using Eling.Desktop.Models;
using Eling.Desktop.Services;
using Eling.Desktop.ViewModels;
using Microsoft.Extensions.Logging.Abstractions;

namespace Eling.Desktop.Tests;

/// <summary>
/// ViewModel-level tests for the Codebase page: the scope and search URLs it
/// builds, the rows it maps, and the stale-answer guard. No window, no UI thread.
/// </summary>
public class CodebaseViewModelTests
{
    private const string RuntimesJson = """
        [
          {"processId":1,"headScopeRoot":"C:\\a","workspaceRoot":"C:\\a","codebaseEnabled":true,"dataDirectory":"d","startTime":"2026-12-01T00:00:00Z","mcpEnabled":true,"mcpTransport":"stdio","lastHeartbeat":"2026-12-01T00:00:00Z","isAlive":true},
          {"processId":2,"headScopeRoot":"C:\\b","workspaceRoot":"C:\\b","codebaseEnabled":true,"dataDirectory":"d","startTime":"2026-12-01T00:00:00Z","mcpEnabled":true,"mcpTransport":"stdio","lastHeartbeat":"2026-12-01T00:00:00Z","isAlive":false}
        ]
        """;

    private const string WorkspaceTreesJson = """
        {"rows":[
          {"root":"C:\\a","name":"a","repositoryRoot":null,"alive":true,"processCount":1},
          {"root":"C:\\b","name":"b","repositoryRoot":null,"alive":false,"processCount":0}],
         "group":"repo",
         "nodes":[
          {"id":"C:\\a","label":"a","path":"C:\\a","root":"C:\\a","alive":true,"roots":["C:\\a"],"isRepository":false,"isWorktree":false,"children":[]},
          {"id":"C:\\b","label":"b","path":"C:\\b","root":"C:\\b","alive":false,"roots":["C:\\b"],"isRepository":false,"isWorktree":false,"children":[]}]}
        """;

    private const string StatusJson = """
        {"scope":"all","projectCount":2,"roots":["C:\\a","C:\\b"],"files":10,"chunks":20,"lastIndexedAt":"2026-12-01T00:00:00Z","watcherActive":true,"dbPath":"C:\\db"}
        """;

    private const string StatsJson = """
        {"tookMs":5,"hits":1,"totalHits":1,"files":1,"chunks":1,"workspaces":2,"workspacesWithHits":1}
        """;

    private static string SearchTopJson => $$"""
        {"query":"","limit":20,"scope":"all","mode":"top","results":[{"projectRoot":"C:\\a","path":"src/a.cs","chunkCount":3,"lastIndexedAt":"2026-12-01T00:00:00Z"}],"stats":{{StatsJson}}}
        """;

    private static string SearchFilesJson => $$"""
        {"query":"a","limit":20,"scope":"all","mode":"files","results":[{"projectRoot":"C:\\a","path":"src/a.cs","chunkCount":2,"lastIndexedAt":"2026-12-01T00:00:00Z"}],"stats":{{StatsJson}}}
        """;

    private static string SearchFastJson => $$"""
        {"query":"fast","limit":20,"scope":"all","mode":"search","results":[{"projectRoot":"C:\\a","path":"fast.cs","startLine":1,"endLine":2,"content":"fast","score":1.0}],"stats":{{StatsJson}}}
        """;

    private static string SearchSlowJson => $$"""
        {"query":"slow","limit":20,"scope":"all","mode":"search","results":[{"projectRoot":"C:\\a","path":"slow.cs","startLine":1,"endLine":2,"content":"slow","score":1.0}],"stats":{{StatsJson}}}
        """;

    private static string Envelope(string data) => "{\"code\":0,\"message\":\"ok\",\"data\":" + data + "}";

    private static HttpResponseMessage Json(string body) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(body)
    };

    private static HttpResponseMessage Respond(HttpRequestMessage request)
    {
        var uri = request.RequestUri!;
        var path = uri.AbsolutePath;
        if (path.EndsWith("/api/coordinator/workspaces/expanded", StringComparison.Ordinal))
            return Json(Envelope("""{"expanded":[],"collapsed":[]}"""));
        if (path.EndsWith("/api/coordinator/workspaces", StringComparison.Ordinal))
            return Json(Envelope(WorkspaceTreesJson));
        if (path.EndsWith("/api/coordinator/runtimes", StringComparison.Ordinal))
            return Json(Envelope(RuntimesJson));
        if (path.EndsWith("/api/coordinator/projects/codebase-statuses", StringComparison.Ordinal))
            return Json(Envelope("[]"));
        if (path.EndsWith("/api/agent/workspaces/", StringComparison.Ordinal)
            || path.EndsWith("/api/agent/workspaces", StringComparison.Ordinal))
            return Json(Envelope("""{"roots":["C:\\a","C:\\b"]}"""));
        if (path.EndsWith("/api/codebase/status", StringComparison.Ordinal))
            return Json(Envelope(StatusJson));
        if (path.EndsWith("/api/codebase/search", StringComparison.Ordinal))
        {
            if (uri.Query.Contains("search=path", StringComparison.Ordinal)) return Json(Envelope(SearchFilesJson));
            if (uri.Query.Contains("q=slow", StringComparison.Ordinal)) return Json(Envelope(SearchSlowJson));
            if (uri.Query.Contains("q=fast", StringComparison.Ordinal)) return Json(Envelope(SearchFastJson));
            return Json(Envelope(SearchTopJson));
        }

        return Json("{}");
    }

    private sealed class RecordingHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, Task<HttpResponseMessage>> _respond;

        public RecordingHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> respond) => _respond = respond;

        public List<string> Urls { get; } = [];

        public TaskCompletionSource<string> ProjectStatusRequested { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var uri = request.RequestUri!;
            lock (Urls)
            {
                Urls.Add(uri.PathAndQuery);
            }

            if (uri.AbsolutePath.EndsWith("/api/codebase/status", StringComparison.Ordinal)
                && uri.Query.Contains("project=", StringComparison.Ordinal))
            {
                ProjectStatusRequested.TrySetResult(uri.Query);
            }

            return _respond(request);
        }
    }

    private static ElingApiClient CreateClient(HttpMessageHandler handler) =>
        new(() => "http://127.0.0.1:1", NullLogger<ElingApiClient>.Instance)
        {
            HttpClientFactory = () => new HttpClient(handler) { BaseAddress = new Uri("http://127.0.0.1:1/") }
        };

    private sealed class FakeLocalBackend : ILocalBackend
    {
        public Task<string?> ProbeAsync(int[] ports, CancellationToken ct) =>
            Task.FromResult<string?>("http://127.0.0.1:4417");

        public Task<string> EnsureRunningAsync(CancellationToken ct) =>
            Task.FromResult("http://127.0.0.1:4417");
    }

    private static CodebaseViewModel CreateViewModel(HttpMessageHandler handler)
    {
        var api = CreateClient(handler);
        var viewer = new CodebaseFileViewModel(api, NullLogger<CodebaseFileViewModel>.Instance);
        var instance = new ElingInstance("local", "This PC", null);
        return new CodebaseViewModel(
            api,
            new InstanceAddress(new InstanceConnection(instance, new FakeLocalBackend())),
            instance,
            viewer,
            NullLogger<CodebaseViewModel>.Instance,
            NullLoggerFactory.Instance,
            uiDispatcher: action =>
            {
                action();
                return true;
            });
    }

    [Fact]
    public async Task LoadAsync_LoadsStatusAndRecentFiles_ForAllWorkspaces()
    {
        var handler = new RecordingHandler(request => Task.FromResult(Respond(request)));
        var vm = CreateViewModel(handler);

        await vm.LoadAsync();

        Assert.Equal(10, vm.Status!.Files);
        Assert.Equal(20, vm.Status.Chunks);
        Assert.Equal(2, vm.Workspaces.Count);
        var row = Assert.Single(vm.Results);
        Assert.Equal("src/a.cs", row.Path);
        Assert.False(row.IsContentHit);
        Assert.Contains(handler.Urls, url => url.StartsWith("/api/codebase/status?scope=all", StringComparison.Ordinal));
        Assert.Contains(handler.Urls, url => url.StartsWith("/api/codebase/search?limit=20&scope=all", StringComparison.Ordinal));
    }

    [Fact]
    public async Task SelectingOneWorkspace_ScopesStatusAndSearchToThatRoot()
    {
        var handler = new RecordingHandler(request => Task.FromResult(Respond(request)));
        var vm = CreateViewModel(handler);
        await vm.LoadAsync();

        _ = vm.SelectOnlyWorkspaceCommand.Execute(vm.Workspaces[0]).FirstAsync().ToTask();
        var statusQuery = await handler.ProjectStatusRequested.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Contains("project=C%3A%5Ca", statusQuery, StringComparison.Ordinal);
        Assert.DoesNotContain("scope=all", statusQuery, StringComparison.Ordinal);
        Assert.False(vm.AllSelected);
        Assert.Equal(1, vm.SelectedWorkspaceCount);
    }

    [Fact]
    public async Task PathScope_SendsSearchParam_AndMapsFileRows()
    {
        var handler = new RecordingHandler(request => Task.FromResult(Respond(request)));
        var vm = CreateViewModel(handler);
        await vm.LoadAsync();

        vm.SearchScope = "path";
        await vm.SearchNowAsync();

        Assert.Contains(handler.Urls, url => url.Contains("search=path", StringComparison.Ordinal));
        var row = Assert.Single(vm.Results);
        Assert.Equal("src/a.cs", row.Path);
        Assert.False(row.IsContentHit);
    }

    [Fact]
    public async Task SlowEarlierSearch_DoesNotOverwriteNewerResults()
    {
        var releaseSlow = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var handler = new RecordingHandler(async request =>
        {
            var uri = request.RequestUri!;
            if (uri.AbsolutePath.EndsWith("/api/codebase/search", StringComparison.Ordinal)
                && uri.Query.Contains("q=slow", StringComparison.Ordinal))
            {
                await releaseSlow.Task;
            }

            return Respond(request);
        });
        var vm = CreateViewModel(handler);
        await vm.LoadAsync();

        vm.Query = "slow";
        var slow = vm.SearchNowAsync();
        vm.Query = "fast";
        var fast = vm.SearchNowAsync();
        await fast;
        releaseSlow.SetResult(true);
        await slow;

        var row = Assert.Single(vm.Results);
        Assert.Equal("fast.cs", row.Path);
        Assert.True(row.IsContentHit);
    }

    [Fact]
    public async Task SearchTabs_KeepTheirOwnQueryAndScope()
    {
        var handler = new RecordingHandler(request => Task.FromResult(Respond(request)));
        var vm = CreateViewModel(handler);
        await vm.LoadAsync();

        await vm.AddTabCommand.Execute().FirstAsync().ToTask();
        vm.Query = "alpha";
        vm.SearchScope = "file";
        var second = vm.ActiveTab!;
        Assert.Equal(2, vm.Tabs.Count);
        Assert.Equal("alpha", second.Query);
        Assert.Equal("file", second.SearchScope);

        await vm.ActivateTabCommand.Execute(vm.Tabs[0]).FirstAsync().ToTask();
        Assert.Equal("", vm.Query);
        Assert.Equal("content", vm.SearchScope);
        Assert.Same(vm.Tabs[0], vm.ActiveTab);
    }

    [Fact]
    public async Task LimitChange_RebuildsTheLadder_AndIsSentWithTheNextSearch()
    {
        var handler = new RecordingHandler(request => Task.FromResult(Respond(request)));
        var vm = CreateViewModel(handler);
        await vm.LoadAsync();

        vm.Limit = 50;
        Assert.Contains(50, vm.LimitOptions);

        vm.Query = "needle";
        await vm.SearchNowAsync();
        Assert.Contains(handler.Urls, url => url.Contains("limit=50", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ViewCodebase_FromWorkspaces_RequestsNativeNavigation()
    {
        var handler = new RecordingHandler(request => Task.FromResult(Respond(request)));
        var folders = new FoldersViewModel(CreateClient(handler), new ElingInstance("local", "This PC", null), NullLogger<FoldersViewModel>.Instance);
        await folders.LoadAsync();
        Assert.NotEmpty(folders.Workspaces);

        string? requested = null;
        folders.OpenCodebaseRequested += root => requested = root;
        await folders.ViewCodebaseCommand.Execute(folders.Workspaces[0]).FirstAsync().ToTask();

        Assert.Equal(folders.Workspaces[0].Root, requested);
    }
}
