using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Eling.Backend.Bootstrap;
using Eling.Backend.Controllers;
using Eling.Backend.Dtos;
using Eling.Core.Projects;
using Eling.Core.Runtime;
using Eling.Core.Scope;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Eling.Backend.Tests;

/// <summary>
/// The runtime list serves two modes on one route. The default keeps memory
/// working exactly as before; <c>includeRegistered</c> is what lets the codebase
/// page list a project that is closed but still indexed.
/// </summary>
[Collection(ElingDataDirCollection.Name)]
public sealed class CoordinatorControllerTests : IAsyncLifetime
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private string _root = null!;
    private HttpClient _client = null!;
    private RuntimeRegistry _registry = null!;
    private JsonWorkspaceRegistry _workspaces = null!;
    private DashboardOwnerLeaseStore _leaseStore = null!;
    private string _leasePath = null!;

    public async Task InitializeAsync()
    {
        _root = Path.Combine(Path.GetTempPath(), "eling-coord-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(_root);

        var dataDir = Path.Combine(_root, "data");
        var userScope = UserScope.Resolve(Path.Combine(dataDir, "user-scope"));
        _workspaces = new JsonWorkspaceRegistry(
            Path.Combine(dataDir, "agent-workspaces.json"));
        _registry = new RuntimeRegistry(
            NullLogger<RuntimeRegistry>.Instance,
            userScope,
            workspaces: _workspaces);

        // The port badges read the machine-wide owner lease file; every test
        // in this class gets a temp copy so none of them sees the real machine.
        _leasePath = Path.Combine(_root, "dashboard-owner-lease.json");
        _leaseStore = new DashboardOwnerLeaseStore(_leasePath);

        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Services.AddSingleton(_registry);
        builder.Services.AddSingleton(_leaseStore);
        builder.Services.AddSingleton(new MemoryChangeBroadcaster());
        builder.Services.AddSingleton(new Eling.Core.Workspaces.WorkspaceExpansionStore(
            Path.Combine(_root, "workspace-expansion.json")));
        // Controllers are discovered from the entry assembly, which under a test
        // host is the test runner; the backend assembly must be added or the
        // route 404s.
        builder.Services
            .AddControllers()
            .AddApplicationPart(typeof(CoordinatorController).Assembly)
            .AddJsonOptions(o => o.JsonSerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase);

        var app = builder.Build();
        app.MapControllers();
        await app.StartAsync();
        _client = app.CreateEnvelopeClient();
    }

    public async Task DisposeAsync()
    {
        _client.Dispose();
        _registry.Dispose();
        _workspaces.Dispose();
        CodebaseRebuildScopeTests.TryDelete(_root);
        await Task.CompletedTask;
    }

    private string Workspace(string name)
    {
        var path = Path.Combine(_root, name);
        Directory.CreateDirectory(path);
        return path;
    }

    private static RuntimeRegistration Registration(string workspace, int processId) => new()
    {
        ProcessId = processId,
        HeadScopeRoot = workspace,
        WorkspaceRoot = workspace,
        CodebaseEnabled = true,
        DataDirectory = Path.Combine(workspace, ".eling"),
        StartTime = DateTimeOffset.UtcNow,
        McpEnabled = true,
        McpTransport = "stdio",
    };

    private async Task<List<JsonElement>> GetAsync(string url)
    {
        var res = await _client.GetAsync(url);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        return await res.Content.ReadFromJsonAsync<List<JsonElement>>(Json) ?? new List<JsonElement>();
    }

    private static string RootOf(JsonElement entry) => entry.GetProperty("workspaceRoot").GetString()!;

    /// <summary>
    /// The default must be unchanged: memory resolves a live service, so a
    /// project it cannot reach must not appear here.
    /// </summary>
    [Fact]
    public async Task DefaultMode_ListsOnlyLiveRuntimes()
    {
        var workspace = Workspace("live-only");
        _registry.Register(Registration(workspace, 501));

        var entries = await GetAsync("/api/coordinator/runtimes");

        Assert.Contains(entries, e => RootOf(e) == workspace);
        Assert.All(entries, e => Assert.True(e.GetProperty("isAlive").GetBoolean()));
    }

    /// <summary>
    /// The whole point: a workspace whose process has exited is still listed
    /// when asked for, because its codebase index is readable. A remembered
    /// workspace has no process, so <c>processId</c> is 0 — the marker the
    /// dashboard uses to tell "remembered" from "running".
    /// </summary>
    [Fact]
    public async Task IncludeRegistered_ListsAWorkspaceWhoseProcessIsGone()
    {
        var workspace = Workspace("closed-but-indexed");
        _registry.Register(Registration(workspace, 502));
        _registry.Unregister(502);

        Assert.Empty(await GetAsync("/api/coordinator/runtimes"));

        var entries = await GetAsync("/api/coordinator/runtimes?includeRegistered=true");

        var entry = Assert.Single(entries, e => RootOf(e) == workspace);
        Assert.False(entry.GetProperty("isAlive").GetBoolean());
        Assert.Equal(0, entry.GetProperty("processId").GetInt32());
        Assert.True(entry.GetProperty("codebaseEnabled").GetBoolean());
    }

    /// <summary>
    /// A live process wins the dedupe: its row must keep the real pid and
    /// heartbeat rather than being replaced by the remembered version.
    /// </summary>
    [Fact]
    public async Task IncludeRegistered_LiveRowWinsOverTheRememberedOne()
    {
        var workspace = Workspace("both-paths");
        _registry.Register(Registration(workspace, 503));

        var entries = await GetAsync("/api/coordinator/runtimes?includeRegistered=true");

        var entry = Assert.Single(entries, e => RootOf(e) == workspace);
        Assert.Equal(503, entry.GetProperty("processId").GetInt32());
        Assert.True(entry.GetProperty("isAlive").GetBoolean());
    }

    /// <summary>
    /// An excluded workspace was excluded when it registered, and that decision
    /// is persisted rather than recomputed — otherwise changing the exclusion
    /// list later would retroactively re-admit it.
    /// </summary>
    [Fact]
    public async Task IncludeRegistered_KeepsAnExcludedProjectExcluded()
    {
        var workspace = Workspace("opted-out");
        var registration = Registration(workspace, 504);
        registration.CodebaseEnabled = false;
        _registry.Register(registration);
        _registry.Unregister(504);

        var entries = await GetAsync("/api/coordinator/runtimes?includeRegistered=true");

        Assert.False(Assert.Single(entries).GetProperty("codebaseEnabled").GetBoolean());
    }

    /// <summary>
    /// A row whose folder is gone stays listed. Deciding what a missing folder
    /// means belongs to the consumer, and pruning here would make the tiles
    /// shrink with no explanation.
    /// </summary>
    [Fact]
    public async Task IncludeRegistered_StillListsAProjectWhoseFolderIsGone()
    {
        var workspace = Workspace("deleted-folder");
        _registry.Register(Registration(workspace, 505));
        _registry.Unregister(505);
        Directory.Delete(workspace);

        var entries = await GetAsync("/api/coordinator/runtimes?includeRegistered=true");

        Assert.Single(entries, e => RootOf(e) == workspace);
    }

    /// <summary>
    /// The UserScope sentinel and the global data root are excluded from project
    /// lists in Alive(); a remembered row must be held to the same rule.
    /// </summary>
    [Fact]
    public async Task IncludeRegistered_ExcludesTheUserScopeSentinel()
    {
        var registration = new RuntimeRegistration
        {
            ProcessId = 506,
            HeadScopeRoot = "UserScope",
            WorkspaceRoot = "UserScope",
            CodebaseEnabled = true,
            DataDirectory = Path.Combine(_root, "global", ".eling"),
            StartTime = DateTimeOffset.UtcNow,
            McpEnabled = true,
            McpTransport = "stdio",
        };
        _registry.Register(registration);
        _registry.Unregister(506);

        var entries = await GetAsync("/api/coordinator/runtimes?includeRegistered=true");

        Assert.DoesNotContain(entries, e => RootOf(e) == "UserScope");
        Assert.DoesNotContain(entries, e => RootOf(e).EndsWith("UserScope", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Several stdio sessions can live in one folder — one per agent harness
    /// session, plus peers and the desktop app. The default stays
    /// deduped because memory and codebase-tool consumers want one root; the
    /// flag returns every live process so the dashboard can aggregate them.
    /// </summary>
    [Fact]
    public async Task AllProcesses_ReturnsEveryLiveRuntimeOfAWorkspace()
    {
        var workspace = Workspace("many-sessions");
        _registry.Register(Registration(workspace, 701));
        _registry.Register(Registration(workspace, 702));
        _registry.Register(Registration(workspace, 703));

        var single = await GetAsync("/api/coordinator/runtimes?includeRegistered=true");
        var all = await GetAsync("/api/coordinator/runtimes?includeRegistered=true&allProcesses=true");

        Assert.Single(single, e => RootOf(e) == workspace);
        Assert.Equal(
            new[] { 701, 702, 703 },
            all.Where(e => RootOf(e) == workspace)
               .Select(e => e.GetProperty("processId").GetInt32())
               .OrderBy(pid => pid)
               .ToArray());
    }

    /// <summary>
    /// The process serving the request owns the dashboard port, so peers can
    /// be told apart without any cross-process lookup.
    /// </summary>
    [Fact]
    public async Task AllProcesses_MarksTheServingProcessAsOwner()
    {
        var workspace = Workspace("owner-marker");
        var own = Environment.ProcessId;
        _registry.Register(Registration(workspace, own));
        _registry.Register(Registration(workspace, 704));

        var all = await GetAsync("/api/coordinator/runtimes?allProcesses=true");

        Assert.Equal(2, all.Count);
        Assert.All(all, entry =>
        {
            var pid = entry.GetProperty("processId").GetInt32();
            Assert.Equal(pid == own, entry.GetProperty("isDashboardOwner").GetBoolean());
        });
    }

    /// <summary>
    /// The flag is additive: a closed-but-remembered workspace still appears
    /// beside the live processes, exactly as it does without the flag.
    /// </summary>
    [Fact]
    public async Task AllProcesses_StillIncludesRememberedWorkspaces()
    {
        var live = Workspace("live-with-memory");
        var closed = Workspace("closed-with-memory");
        _registry.Register(Registration(live, 705));
        _registry.Register(Registration(closed, 706));
        _registry.Unregister(706);

        var all = await GetAsync("/api/coordinator/runtimes?includeRegistered=true&allProcesses=true");

        Assert.Contains(all, e => RootOf(e) == live && e.GetProperty("isAlive").GetBoolean());
        Assert.Contains(all, e => RootOf(e) == closed && !e.GetProperty("isAlive").GetBoolean());
    }

    [Fact]
    public async Task SqliteWorkspacesRegistry_DoesNotRecord_UserScopeOrRelativePaths()
    {
        _workspaces.Record(new RegisteredWorkspace(
            string.Empty,
            "UserScope",
            "UserScope",
            true,
            DateTimeOffset.UtcNow,
            DateTimeOffset.UtcNow));

        _workspaces.Record(new RegisteredWorkspace(
            string.Empty,
            "relative/path",
            "relative/path",
            true,
            DateTimeOffset.UtcNow,
            DateTimeOffset.UtcNow));

        var list = await _workspaces.ListAsync();
        Assert.DoesNotContain(list, w => w.WorkspaceRoot.EndsWith("UserScope", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(list, w => w.WorkspaceRoot.Contains("relative", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task SqliteWorkspacesRegistry_ExcludesSmokeTestDirectories()
    {
        var smokeDir = Path.Combine(Path.GetTempPath(), "eling-smoke-" + Guid.NewGuid().ToString("N")[..8]);
        var registration = Registration(smokeDir, 508);
        _registry.Register(registration);

        var list = await _workspaces.ListAsync();
        Assert.DoesNotContain(list, w => w.WorkspaceRoot.StartsWith(smokeDir, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task IncludeRegistered_ExcludesOpenCodeConfigDirectories()
    {
        var userHome = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var opencodeDir = Path.Combine(userHome, ".config", "opencode");
        var registration = Registration(opencodeDir, 507);
        _registry.Register(registration);

        var entries = await GetAsync("/api/coordinator/runtimes?includeRegistered=true");

        Assert.DoesNotContain(entries, e => RootOf(e) == opencodeDir);
    }

    /// <summary>No param, no registry configured: the endpoint still answers.</summary>
    [Fact]
    public async Task DefaultMode_WorksWithoutARegistry()
    {
        var res = await _client.GetAsync("/api/coordinator/runtimes");

        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
    }

    [Fact]
    public async Task DeleteProject_RemovesWorkspaceAndDeletesAssociatedItems()
    {
        var workspace = Workspace("to-delete");
        var dotEling = Path.Combine(workspace, ".eling");
        Directory.CreateDirectory(dotEling);
        _registry.Register(Registration(workspace, 601));

        var deletePayload = new DeleteProjectRequest(workspace, DeleteCodebaseIndex: true, DeleteDotEling: true);
        var postRes = await _client.PostAsJsonAsync("/api/coordinator/project/delete", deletePayload);

        Assert.Equal(HttpStatusCode.OK, postRes.StatusCode);
        var entries = await GetAsync("/api/coordinator/runtimes?includeRegistered=true");
        Assert.DoesNotContain(entries, e => RootOf(e) == workspace);
        Assert.False(Directory.Exists(dotEling));
    }

    /// <summary>
    /// The registry row is one component among three, not the point of the
    /// dialog: a user may want to clear only the index cache (or the .eling
    /// data) and keep the workspace listed. Ask, and it stays.
    /// </summary>
    [Fact]
    public async Task DeleteProject_WithRegistryKept_KeepsWorkspaceAndDeletesRest()
    {
        var workspace = Workspace("keep-registry");
        var dotEling = Path.Combine(workspace, ".eling");
        Directory.CreateDirectory(dotEling);
        _registry.Register(Registration(workspace, 601));

        var deletePayload = new DeleteProjectRequest(
            workspace,
            DeleteCodebaseIndex: true,
            DeleteDotEling: true,
            DeleteRegistry: false);
        var postRes = await _client.PostAsJsonAsync("/api/coordinator/project/delete", deletePayload);

        Assert.Equal(HttpStatusCode.OK, postRes.StatusCode);
        var entries = await GetAsync("/api/coordinator/runtimes?includeRegistered=true");
        Assert.Contains(entries, e => RootOf(e) == workspace);
        Assert.False(Directory.Exists(dotEling));
    }

    /// <summary>
    /// The delete must actually remove the index file.
    /// <para>
    /// The order here is the one the dashboard produces: the Workspaces page
    /// loads <c>/api/coordinator/projects/codebase-statuses</c> first, which
    /// opens the index read-only, and the user then deletes the workspace. A
    /// read that leaves the file handle open makes the file undeletable on
    /// Windows, so the index survived a delete that the UI reported as
    /// successful.
    /// </para>
    /// </summary>
    [Fact]
    public async Task DeleteProject_WithDeleteCodebaseIndex_ActuallyDeletesDatabaseFile()
    {
        var workspace = Workspace("delete-codebase-index");
        _registry.Register(Registration(workspace, 602));

        var dbPath = ElingPaths.ResolveCodebaseDbPath(workspace);
        Directory.CreateDirectory(Path.GetDirectoryName(dbPath)!);
        var writer = new Eling.Core.Codebase.SqliteCodebaseIndex(dbPath);
        await writer.ReplaceChunksAsync(
            "src/App.cs", "h1", 1, 42,
            [new Eling.Core.Codebase.CodebaseChunk("src/App.cs", 1, 42, "public sealed class App { }")]);
        writer.Dispose();
        Assert.True(File.Exists(dbPath));

        // The dashboard's status read: the same read that used to hold the file.
        var statuses = await _client.GetAsync("/api/coordinator/projects/codebase-statuses");
        Assert.Equal(HttpStatusCode.OK, statuses.StatusCode);

        // Delete the codebase index only, keeping the registry row.
        var deletePayload = new DeleteProjectRequest(
            workspace,
            DeleteCodebaseIndex: true,
            DeleteDotEling: false,
            DeleteRegistry: false);
        var postRes = await _client.PostAsJsonAsync("/api/coordinator/project/delete", deletePayload);

        Assert.Equal(HttpStatusCode.OK, postRes.StatusCode);
        Assert.False(File.Exists(dbPath), $"Expected {dbPath} to be deleted, but it still exists!");
        Assert.False(File.Exists(dbPath + "-wal"), $"Expected {dbPath}-wal to be deleted, but it still exists!");
    }

    /// <summary>
    /// The delete is best-effort per component, so a component that could not
    /// be removed has to be reported. A response that claims success while
    /// the index is still on disk is what made this look like "the delete
    /// does nothing".
    /// </summary>
    [Fact]
    public async Task DeleteProject_ReportsSuccessAndNoWarnings_WhenEverythingWasRemoved()
    {
        var workspace = Workspace("delete-clean");
        _registry.Register(Registration(workspace, 603));

        var dbPath = ElingPaths.ResolveCodebaseDbPath(workspace);
        Directory.CreateDirectory(Path.GetDirectoryName(dbPath)!);
        var writer = new Eling.Core.Codebase.SqliteCodebaseIndex(dbPath);
        await writer.EnsureCreatedAsync();
        writer.Dispose();

        var deletePayload = new DeleteProjectRequest(
            workspace,
            DeleteCodebaseIndex: true,
            DeleteDotEling: false,
            DeleteRegistry: true);
        var postRes = await _client.PostAsJsonAsync("/api/coordinator/project/delete", deletePayload);

        Assert.Equal(HttpStatusCode.OK, postRes.StatusCode);
        var body = await postRes.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(body.GetProperty("success").GetBoolean());
        Assert.Empty(body.GetProperty("warnings").EnumerateArray());
        Assert.False(File.Exists(dbPath));
    }

    /// <summary>
    /// The delete works even when another process holds the index file open.
    /// <para>
    /// This is the case the user hits in practice: another eling session is
    /// running IN this workspace, so its indexer holds the database open, and
    /// Windows refuses to delete an open file. The file cannot be removed
    /// then — but the CONTENT can, through SQLite, and the content is what
    /// "delete the codebase index" means.
    /// </para>
    /// </summary>
    [Fact]
    public async Task DeleteProject_WithTheIndexHeldOpen_StillEmptiesTheIndex()
    {
        var workspace = Workspace("delete-locked-index");
        _registry.Register(Registration(workspace, 604));

        var dbPath = ElingPaths.ResolveCodebaseDbPath(workspace);
        Directory.CreateDirectory(Path.GetDirectoryName(dbPath)!);
        var writer = new Eling.Core.Codebase.SqliteCodebaseIndex(dbPath);
        await writer.ReplaceChunksAsync(
            "src/App.cs", "h1", 1, 42,
            [new Eling.Core.Codebase.CodebaseChunk("src/App.cs", 1, 42, "public sealed class App { }")]);
        writer.Dispose();

        // Another process holds the file open, exactly like a live eling
        // session running in this workspace.
        var holder = new Microsoft.Data.Sqlite.SqliteConnection(
            $"Data Source={dbPath};Pooling=False");
        await holder.OpenAsync();
        await using (var cmd = holder.CreateCommand())
        {
            cmd.CommandText = "SELECT COUNT(*) FROM codebase_files;";
            await cmd.ExecuteScalarAsync();
        }

        try
        {
            var deletePayload = new DeleteProjectRequest(
                workspace,
                DeleteCodebaseIndex: true,
                DeleteDotEling: false,
                DeleteRegistry: false);
            var postRes = await _client.PostAsJsonAsync("/api/coordinator/project/delete", deletePayload);

            Assert.Equal(HttpStatusCode.OK, postRes.StatusCode);
            var body = await postRes.Content.ReadFromJsonAsync<JsonElement>();

            // The user asked for a delete; a delete happened. The file may
            // remain (the other process holds it), but the index is empty.
            Assert.True(body.GetProperty("success").GetBoolean(),
                "the delete should succeed: " + body.GetProperty("warnings").ToString());
            Assert.Empty(body.GetProperty("warnings").EnumerateArray());

            using var check = new Eling.Core.Codebase.SqliteCodebaseIndex(dbPath, readOnly: true);
            var stats = await check.GetStatsAsync();
            Assert.Equal(0, stats.FileCount);
            Assert.Equal(0, stats.ChunkCount);
        }
        finally
        {
            await holder.DisposeAsync();
        }
    }

    private static int[] PortsOf(JsonElement entry) =>
        entry.TryGetProperty("ownedDashboardPorts", out var ports) && ports.ValueKind == JsonValueKind.Array
            ? ports.EnumerateArray().Select(p => p.GetInt32()).ToArray()
            : [];

    /// <summary>
    /// Ownership is a machine-wide fact in the lease file: a workspace running
    /// both eling (4317) and eling dev (4417) carries both ports on one card,
    /// each on the runtime whose PID holds it.
    /// </summary>
    [Fact]
    public async Task AllProcesses_MarksEveryLeaseHolderWithItsOwnPort()
    {
        var workspace = Workspace("two-ports");
        await _leaseStore.TryAcquireAsync(4317, 704, startTicks: 0);
        await _leaseStore.TryAcquireAsync(4417, 501, startTicks: 0);
        _registry.Register(Registration(workspace, 704));
        _registry.Register(Registration(workspace, 501));

        var all = await GetAsync("/api/coordinator/runtimes?allProcesses=true");

        var byPid = all.ToDictionary(e => e.GetProperty("processId").GetInt32());
        Assert.Equal(new[] { 4317 }, PortsOf(byPid[704]));
        Assert.Equal(new[] { 4417 }, PortsOf(byPid[501]));
    }

    /// <summary>
    /// A lease whose heartbeat is past the hard grace belongs to a dead owner:
    /// it must be swept, not attached to whichever process reused its PID.
    /// </summary>
    [Fact]
    public async Task AllProcesses_DropsStaleLeaseInsteadOfMarkingItsPid()
    {
        var workspace = Workspace("stale-lease");
        _registry.Register(Registration(workspace, 704));
        await File.WriteAllTextAsync(_leasePath, """
            {"leases":[{"leaseId":"01STALE","port":4417,"processId":704,"processStartTicks":0,
            "since":"2026-01-01T00:00:00+00:00","lastHeartbeat":"2026-01-01T00:00:00+00:00","ttlSeconds":30}]}
            """);

        var entries = await GetAsync("/api/coordinator/runtimes?allProcesses=true");

        Assert.Empty(PortsOf(Assert.Single(entries)));
    }

    /// <summary>
    /// The extra badges are informational: an unreadable lease file must not
    /// fail the runtime list, and the serving process still marks itself.
    /// </summary>
    [Fact]
    public async Task GetRuntimesAsync_UnreadableLeaseFile_KeepsTheServingOwnerFields()
    {
        var workspace = Workspace("lease-unreadable");
        _registry.Register(Registration(workspace, Environment.ProcessId));
        var unreadable = new DashboardOwnerLeaseStore(
            _leasePath,
            readFile: _ => throw new IOException("lease file unreadable"));
        var controller = new CoordinatorController(
            _registry,
            new MemoryChangeBroadcaster(),
            new Eling.Core.Workspaces.WorkspaceExpansionStore(Path.Combine(_root, "expansion.json")),
            leaseStore: unreadable);

        var response = await controller.GetRuntimesAsync(allProcesses: true);

        var ok = Assert.IsType<OkObjectResult>(response.Result);
        var entry = Assert.Single(Assert.IsAssignableFrom<IReadOnlyCollection<RuntimeInfoDto>>(ok.Value));
        Assert.True(entry.IsDashboardOwner);
        Assert.Equal(DashboardPort.Resolve(), entry.DashboardPort);
        Assert.Null(entry.OwnedDashboardPorts);
    }
}
