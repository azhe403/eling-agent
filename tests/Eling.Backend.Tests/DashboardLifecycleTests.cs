using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text.Json;
using Eling.Backend.Bootstrap;

namespace Eling.Backend.Tests;

/// <summary>
/// Pecut 9 dashboard coordinator lifecycle, exercised through real processes:
/// N projects = N eling processes + exactly one eling-dashboard on an isolated test dashboard port.
/// Same collection as McpProcessTests (sequential) because they contend for the
/// same port. Liveness intervals are shortened via env vars.
/// </summary>
[Collection("ProcessTests")]
public sealed class DashboardLifecycleTests : IAsyncLifetime
{
    private static readonly TimeSpan LifecycleTimeout = TimeSpan.FromSeconds(20);

    private readonly List<TestProcess> _processes = [];
    private readonly List<string> _tempDirs = [];
    private readonly List<System.Collections.Concurrent.ConcurrentQueue<string>> _stderrLines = [];
    // Several tests spawn their backends in parallel; plain List<T>.Add is not
    // thread-safe and could drop a process from DisposeAsync cleanup.
    private readonly object _processLock = new();
    // The spawned dashboard answers through the API envelope like every other
    // HTTP consumer (HealthEndpointTests, dashboard apiFetch): unwrap before
    // reading /health's pid or the runtimes array instead of hitting the raw body.
    private readonly HttpClient _client = new(new EnvelopeTestHandler { InnerHandler = new HttpClientHandler() }) { Timeout = TimeSpan.FromSeconds(2), BaseAddress = new Uri(TestProcesses.BaseUrl) };

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        foreach (var process in _processes)
        {
            try
            {
                if (!process.Process.HasExited) process.Process.Kill(entireProcessTree: true);
                process.Process.Dispose();
            }
            catch (Exception ex)
            {
                TestLogs.Log("test cleanup: kill dashboard process failed", ex);
            }
        }

        _client.Dispose();

        // Wait for the dashboard to release port 4317 so the next test starts clean.
        var deadline = DateTime.UtcNow + LifecycleTimeout;
        while (DateTime.UtcNow < deadline && await TestProcesses.DashboardAliveAsync(_client))
        {
            await Task.Delay(200);
        }

        foreach (var dir in _tempDirs)
        {
            try { Directory.Delete(dir, recursive: true); } catch (Exception ex) { TestLogs.Log("test cleanup: delete temp dir failed", ex); }
        }
    }

    private TestProcess StartRuntime(IDictionary<string, string>? extraEnv = null)
    {
        var dir = Path.Combine(Path.GetTempPath(), "eling-lifecycle-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        // Real projects carry their own .eling; without one, ProjectScope walks
        // up past the temp dir and may land on an ancestor's store (e.g. a live
        // session rooted at the user profile).
        Directory.CreateDirectory(Path.Combine(dir, ".eling"));
        lock (_processLock) _tempDirs.Add(dir);

        // Lease timings go to the child process only. The config resolvers read
        // process-wide env vars, so mutating them in the testhost would race the
        // other process-test collections.
        var env = new Dictionary<string, string>(TestProcesses.TestTimingEnv);
        if (extraEnv is not null)
        {
            foreach (var (key, value) in extraEnv) env[key] = value;
        }

        var process = TestProcesses.Start(TestProcesses.HostDll, dir, args: [], env: env);
        var stderrLines = new System.Collections.Concurrent.ConcurrentQueue<string>();
        lock (_processLock)
        {
            _processes.Add(process);
            _stderrLines.Add(stderrLines);
        }
        _ = Task.Run(async () =>
        {
            while (await TestProcesses.ReadLineAsync(process.Stderr, CancellationToken.None) is { } line)
            {
                stderrLines.Enqueue(line);
            }
        });
        return process;
    }

    private string DumpDiagnostics()
    {
        var all = string.Join("\n", _stderrLines.SelectMany(q => q.ToArray()));
        return all.Length > 3000 ? all[..3000] : all;
    }

    private static IDictionary<string, string> LeaseTimingEnv => new Dictionary<string, string>
    {
        // Keep the TTL well above startup jitter: ten concurrent processes do a
        // lot of indexing while the owner's heartbeat is finding its cadence.
        ["ELING_DASHBOARD_LEASE_TTL_MS"] = "5000",
        ["ELING_DASHBOARD_HEARTBEAT_MS"] = "1000",
        ["ELING_DASHBOARD_LEASE_POLL_MS"] = "500"
    };

    // Spawned backends inherit ELING_AGENT_DATA_DIR = TestUserScope, so this is
    // the exact lease file they use. The testhost's own env is left untouched.
    private static DashboardOwnerLeaseStore LeaseStore
        => new(Path.Combine(TestProcesses.TestUserScope, "dashboard-owner-lease.json"));

    private async Task<string> FullLogsAsync()
    {
        // stderr is drained by background readers; give them a moment to catch up.
        await Task.Delay(100);
        return string.Join("\n", _stderrLines.SelectMany(q => q.ToArray()));
    }

    private int OwnerCount()
        => _stderrLines.Count(q => q.ToArray().Any(line =>
            line.Contains("OWNER, binding Kestrel", StringComparison.Ordinal)));

    private async Task WaitForLeaseReleasedAsync()
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(5);
        while (DateTime.UtcNow < deadline && await LeaseStore.ReadAsync(TestProcesses.TestDashboardPort) is not null)
        {
            await Task.Delay(100);
        }
    }

    private static string LeaseFilePath
        => Path.Combine(TestProcesses.TestUserScope, "dashboard-owner-lease.json");

    private static async Task ClearLeaseAsync()
        => await File.WriteAllTextAsync(LeaseFilePath, """{"leases":[]}""");

    /// <summary>Closes stdin so the MCP runtime exits cleanly and unregisters.</summary>
    private static async Task GracefulStopAsync(TestProcess process)
    {
        try
        {
            process.Stdin.CompleteWriting();
        }
        catch (Exception ex)
        {
            TestLogs.Log("test cleanup: close process stdin failed", ex);
        }

        await process.Process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
    }

    private async Task<int> WaitForDashboardAsync()
    {
        var pid = await TestProcesses.WaitForDashboardPidAsync(_client, LifecycleTimeout);
        Assert.True(pid.HasValue, $"Dashboard did not become healthy. Runtime stderr:\n{DumpDiagnostics()}");
        return pid.Value;
    }

    /// <summary>
    /// Waits until the recorded lease and /health name the same owner. An owner
    /// may legitimately hand the lease over before the dashboard is first seen
    /// healthy, so the first /health pid is not a stable assertion target.
    /// </summary>
    private async Task<int?> WaitForSteadyOwnerAsync(HttpClient client, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            var lease = await LeaseStore.ReadAsync(TestProcesses.TestDashboardPort);
            if (lease is not null)
            {
                var healthyPid = await TestProcesses.WaitForDashboardPidAsync(client, TimeSpan.FromSeconds(2));
                if (healthyPid == lease.ProcessId) return healthyPid;
            }

            await Task.Delay(200);
        }

        return null;
    }

    /// <summary>
    /// Waits until no dashboard answers on 4317, so every test starts from a
    /// known state regardless of what the previous test left behind.
    /// </summary>
    private async Task WaitForCleanPortAsync()
    {
        // The lease file lives in the shared per-run user scope; a previous test
        // that was killed mid-assertion can leave a record behind. Start clean.
        await ClearLeaseAsync();
        var consecutiveDown = 0;
        var deadline = DateTime.UtcNow + LifecycleTimeout;
        while (DateTime.UtcNow < deadline && consecutiveDown < 3)
        {
            consecutiveDown = await TestProcesses.DashboardAliveAsync(_client) ? 0 : consecutiveDown + 1;
            await Task.Delay(200);
        }

        Assert.True(consecutiveDown >= 3, $"Port {TestProcesses.TestDashboardPort} never settled before the test started.");
    }

    private async Task<List<JsonElement>> WaitForRuntimeCountAsync(int expected, TimeSpan? timeout = null)
    {
        List<JsonElement>? last = null;
        var deadline = DateTime.UtcNow + (timeout ?? LifecycleTimeout);
        while (DateTime.UtcNow < deadline)
        {
            last = await TestProcesses.TryGetRuntimesAsync(_client);
            if (last is { Count: var count } && count >= expected) return last;
            await Task.Delay(200);
        }

        return last ?? [];
    }

    private async Task<List<JsonElement>> WaitUntilRuntimeGoneAsync(int processId)
    {
        List<JsonElement>? last = null;
        var deadline = DateTime.UtcNow + LifecycleTimeout;
        while (DateTime.UtcNow < deadline)
        {
            last = await TestProcesses.TryGetRuntimesAsync(_client);
            if (last is not null && last.All(r => r.GetProperty("processId").GetInt32() != processId)) return last;
            await Task.Delay(200);
        }

        return last ?? [];
    }

    [Fact]
    public async Task StartRuntime_FirstInstance_StartsDashboardAndRegistersSelf()
    {
        await WaitForCleanPortAsync();
        var runtime = StartRuntime();
        var dashboardPid = await WaitForDashboardAsync();

        var runtimes = await WaitForRuntimeCountAsync(1);
        var entry = Assert.Single(runtimes);

        Assert.Equal(runtime.Process.Id, entry.GetProperty("processId").GetInt32());
        Assert.Equal(Path.GetFullPath(_tempDirs[0]), entry.GetProperty("headScopeRoot").GetString());
        Assert.True(Directory.Exists(entry.GetProperty("dataDirectory").GetString()));
        // In the merged single-binary architecture, the backend process IS the
        // dashboard owner: /health returns Environment.ProcessId, which is also
        // the runtime's pid. They are intentionally equal.
        Assert.Equal(dashboardPid, runtime.Process.Id);
    }

    [Fact]
    public async Task StartRuntime_SecondInstance_ReusesExistingDashboard()
    {
        await WaitForCleanPortAsync();
        var first = StartRuntime();
        var dashboardPid = await WaitForDashboardAsync();
        await WaitForRuntimeCountAsync(1);

        var second = StartRuntime();
        await WaitForRuntimeCountAsync(2);

        // The peer also self-registers via mcpHost in Program.cs, so both
        // owner and peer are reported in runtimes. We assert the dashboard pid is
        // unchanged (no second owner took over) and that the second process
        // can still be gracefully stopped.
        var currentPid = await TestProcesses.WaitForDashboardPidAsync(_client, TimeSpan.FromSeconds(5));
        Assert.Equal(dashboardPid, currentPid);

        var runtimes = await TestProcesses.GetRuntimesAsync(_client);
        var roots = runtimes.Select(r => r.GetProperty("headScopeRoot").GetString()).ToHashSet();
        Assert.Contains(Path.GetFullPath(_tempDirs[0]), roots);  // owner registered
        Assert.Contains(Path.GetFullPath(_tempDirs[1]), roots);  // peer registered

        // Both processes are still alive: second is MCP-only, first is owner.
        Assert.False(first.Process.HasExited, "Owner must still be alive.");
        Assert.False(second.Process.HasExited, "Peer must still be alive (MCP-only).");

        await GracefulStopAsync(second);
        await GracefulStopAsync(first);
    }

    [Fact]
    public async Task StartRuntime_MultipleSimultaneous_ConvergesToSingleDashboard()
    {
        await WaitForCleanPortAsync();
        // Three runtimes race; every loser must exit cleanly instead of killing
        // the winner, and all three must end up registered on the single winner.
        var starters = Enumerable.Range(0, 3).Select(_ => Task.Run(() => StartRuntime())).ToArray();
        await Task.WhenAll(starters);

        var dashboardPid = await WaitForDashboardAsync();
        await WaitForRuntimeCountAsync(3);

        // The winner keeps serving; no second dashboard takes over.
        for (var attempt = 0; attempt < 5; attempt++)
        {
            var currentPid = await TestProcesses.WaitForDashboardPidAsync(_client, TimeSpan.FromSeconds(2));
            Assert.Equal(dashboardPid, currentPid);
        }

        foreach (var process in _processes.ToList())
        {
            await GracefulStopAsync(process);
        }
    }

    [Fact]
    public async Task StopRuntime_FirstInstance_RemovesRuntimeKeepsDashboardAlive()
    {
        await WaitForCleanPortAsync();
        var first = StartRuntime();
        await WaitForDashboardAsync();
        await WaitForRuntimeCountAsync(1);

        var second = StartRuntime();
        await WaitForRuntimeCountAsync(2);

        await GracefulStopAsync(first);

        var remaining = await WaitUntilRuntimeGoneAsync(first.Process.Id);
        var survivor = Assert.Single(remaining);
        Assert.Equal(second.Process.Id, survivor.GetProperty("processId").GetInt32());

        // Dashboard still serving for the surviving runtime.
        Assert.True(await TestProcesses.DashboardAliveAsync(_client));

        await GracefulStopAsync(second);
    }

    [Fact]
    public async Task StopRuntime_LastInstance_StopsDashboard()
    {
        await WaitForCleanPortAsync();
        var runtime = StartRuntime();
        await WaitForDashboardAsync();
        await WaitForRuntimeCountAsync(1);

        await GracefulStopAsync(runtime);

        var deadline = DateTime.UtcNow + LifecycleTimeout;
        while (DateTime.UtcNow < deadline && await TestProcesses.DashboardAliveAsync(_client))
        {
            await Task.Delay(200);
        }

        Assert.False(await TestProcesses.DashboardAliveAsync(_client),
            "Dashboard must shut down after the last runtime disappears.");
    }

    [Fact]
    public async Task KillRuntime_WithoutUnregister_EventuallyDisappearsFromRegistry()
    {
        await WaitForCleanPortAsync();
        var runtime = StartRuntime();
        await WaitForDashboardAsync();
        await WaitForRuntimeCountAsync(1);

        // Crash-style death: no graceful unregister, liveness sweeper must reap it.
        // Capture the id before Kill: Process.Id throws once the process exits.
        var pid = runtime.Process.Id;
        runtime.Process.Kill(entireProcessTree: true);

        var remaining = await WaitUntilRuntimeGoneAsync(pid);
        Assert.Empty(remaining);
    }

    /// <summary>
    /// Verifies the in-place port takeover: when the owner backend exits, a
    /// MCP-only peer that lost the initial port race must promote itself to
    /// owner via the poll loop, not stay MCP-only forever. The promoted peer
    /// then serves /health on the same port within the takeover interval.
    /// </summary>
    [Fact]
    public async Task StartRuntime_OwnerExits_PeerPromotesToOwner()
    {
        await WaitForCleanPortAsync();

        // Backend #1 wins the race → owner mode: binds the port, serves HTTP,
        // and /health reports its own ProcessId.
        var first = StartRuntime();
        var ownerPid = await WaitForDashboardAsync();
        await WaitForRuntimeCountAsync(1);

        // Backend #2 sees the port taken → MCP-only peer (no HTTP surface).
        var second = StartRuntime();
        await WaitForRuntimeCountAsync(2);

        // The owner still answers /health after the peer joins.
        var currentPid = await TestProcesses.WaitForDashboardPidAsync(_client, TimeSpan.FromSeconds(5));
        Assert.Equal(ownerPid, currentPid);

        // Graceful shutdown of the owner. The peer's poll loop may promote
        // itself as soon as the OS releases the port, so the port might
        // already be bound by the peer before this wait returns.
        await GracefulStopAsync(first);

        // Bounded observation: the peer should now serve HTTP on the same
        // port (promoted itself to owner) within ELING_TAKEOVER_MS + margin.
        // We do NOT assert an intermediate "port free" state because the
        // takeover may be effectively instantaneous; the end state is what
        // matters.
        var tookOverPid = await TestProcesses.WaitForDashboardPidAsync(_client, TimeSpan.FromSeconds(10));
        Assert.NotNull(tookOverPid);
        Assert.NotEqual(ownerPid, tookOverPid!.Value);
        Assert.Equal(second.Process.Id, tookOverPid.Value);

        // Promotee's runtime registry should now show 1 alive runtime (the peer itself).
        // The original owner should NOT reappear.
        var runtimes = await WaitForRuntimeCountAsync(1);
        var entry = Assert.Single(runtimes);
        Assert.Equal(second.Process.Id, entry.GetProperty("processId").GetInt32());

        await GracefulStopAsync(second);
    }

    /// <summary>
    /// A crashed owner leaves its lease behind. The peer must reclaim it by
    /// lease TTL (not by probing the port), promote in place, and keep its MCP
    /// stdio pipe alive the whole time.
    /// </summary>
    [Fact]
    public async Task OwnerDies_PeerPromotes_WithoutPortPolling()
    {
        await WaitForCleanPortAsync();

        var first = StartRuntime(LeaseTimingEnv);
        var ownerPid = await WaitForDashboardAsync();
        await WaitForRuntimeCountAsync(1);

        var second = StartRuntime(LeaseTimingEnv);
        await WaitForRuntimeCountAsync(2);
        Assert.False(second.Process.HasExited, "The peer must be alive before the owner dies.");
        await Task.Delay(200); // let stderr readers drain before counting owners
        Assert.Equal(1, OwnerCount()); // exactly one owner before the crash

        // Crash-style death: no graceful lease release, no stdin close.
        first.Process.Kill(entireProcessTree: true);

        // TTL (5 s) + poll (500 ms) + startup margin.
        var promotedPid = await TestProcesses.WaitForDashboardPidAsync(_client, TimeSpan.FromSeconds(15));
        Assert.Equal(second.Process.Id, promotedPid);
        Assert.False(second.Process.HasExited, "The promoted peer's MCP stdio connection must stay open.");

        var runtimes = await WaitForRuntimeCountAsync(1);
        Assert.Equal(second.Process.Id, Assert.Single(runtimes).GetProperty("processId").GetInt32());

        await Task.Delay(200); // let stderr readers drain before inspecting logs
        var logs = await FullLogsAsync();
        Assert.DoesNotContain("Peer promotion timeout", logs);
        Assert.DoesNotContain("HTTP host crashed", logs);

        await GracefulStopAsync(second);
    }

    /// <summary>
    /// Ten backends racing for one port must settle through the atomic lease:
    /// one owner, nine waiting peers, and no port-promotion timeout storm.
    /// </summary>
    [Fact]
    public async Task TenConcurrentStarts_ProduceNoPromotionTimeout()
    {
        await WaitForCleanPortAsync();

        var starters = Enumerable.Range(0, 10)
            .Select(_ => Task.Run(() => StartRuntime(LeaseTimingEnv)))
            .ToArray();
        await Task.WhenAll(starters);

        // Ten simultaneous startups make /health slow; the shared 2 s test client
        // would time out on indexing noise rather than on a missing dashboard.
        using var patientClient = new HttpClient(new EnvelopeTestHandler { InnerHandler = new HttpClientHandler() })
        {
            Timeout = TimeSpan.FromSeconds(10),
            BaseAddress = new Uri(TestProcesses.BaseUrl)
        };
        // Ten concurrent cold starts each rebuild the audit index and scan the
        // skill catalog; /health can take close to a minute on a loaded machine.
        var longerWait = TimeSpan.FromSeconds(90);
        var firstHealthyPid = await TestProcesses.WaitForDashboardPidAsync(patientClient, longerWait);
        Assert.True(firstHealthyPid.HasValue, $"Dashboard did not become healthy. Runtime stderr:\n{DumpDiagnostics()}");
        await WaitForRuntimeCountAsync(10, longerWait);
        Assert.Contains(_processes, p => p.Process.Id == firstHealthyPid!.Value);

        // Steady state: the lease and /health name the same single owner, and
        // that owner stays put across several peer poll intervals. Cumulative
        // "OWNER" log lines are not used: an owner can legitimately hand the
        // lease over before the dashboard is first observed as healthy.
        var ownerPid = await WaitForSteadyOwnerAsync(patientClient, longerWait);
        Assert.True(ownerPid.HasValue,
            $"Lease and dashboard never agreed on an owner. Runtime stderr:\n{DumpDiagnostics()}");
        Assert.Contains(_processes, p => p.Process.Id == ownerPid!.Value);
        await Task.Delay(TimeSpan.FromSeconds(3));
        var settledLease = await LeaseStore.ReadAsync(TestProcesses.TestDashboardPort);
        Assert.NotNull(settledLease);
        Assert.Equal(ownerPid!.Value, settledLease!.ProcessId);
        var healthyPid = await TestProcesses.WaitForDashboardPidAsync(patientClient, TimeSpan.FromSeconds(15));
        Assert.True(healthyPid.HasValue, $"Dashboard stopped answering. Runtime stderr:\n{DumpDiagnostics()}");
        Assert.Equal(ownerPid.Value, healthyPid!.Value);

        var logs = await FullLogsAsync();
        Assert.DoesNotContain("Peer promotion timeout", logs);
        Assert.DoesNotContain("HTTP host crashed", logs);

        await Task.WhenAll(_processes.ToList().Select(GracefulStopAsync));
    }

    [Fact]
    public async Task GracefulShutdown_ReleasesLease()
    {
        await WaitForCleanPortAsync();

        var runtime = StartRuntime(LeaseTimingEnv);
        await WaitForDashboardAsync();

        var held = await LeaseStore.ReadAsync(TestProcesses.TestDashboardPort);
        Assert.NotNull(held);
        Assert.Equal(runtime.Process.Id, held!.ProcessId);

        await GracefulStopAsync(runtime);

        await WaitForLeaseReleasedAsync();
        Assert.Null(await LeaseStore.ReadAsync(TestProcesses.TestDashboardPort));
    }

    /// <summary>
    /// The lease holder still wins ownership when the port is occupied by a
    /// foreign process. Its Kestrel bind must fail cleanly, release the lease,
    /// and step back to peer mode without an "HTTP host crashed" ERROR.
    /// </summary>
    [Fact]
    public async Task ForeignListener_LeaseHolderReleases_AndStepsBackToPeer()
    {
        await WaitForCleanPortAsync();

        var listener = new TcpListener(IPAddress.Loopback, TestProcesses.TestDashboardPort);
        listener.Start();
        try
        {
            var runtime = StartRuntime(LeaseTimingEnv);
            await Task.Delay(TimeSpan.FromSeconds(3));

            Assert.False(runtime.Process.HasExited, "MCP stdio must survive a bind failure.");
            Assert.False(await TestProcesses.DashboardAliveAsync(_client),
                "A foreign TCP listener must not serve the dashboard.");

            await WaitForLeaseReleasedAsync();
            Assert.Null(await LeaseStore.ReadAsync(TestProcesses.TestDashboardPort));

            var logs = await FullLogsAsync();
            Assert.Contains("OWNER, binding Kestrel", logs);
            Assert.DoesNotContain("HTTP host crashed", logs);
        }
        finally
        {
            listener.Stop();
        }
    }

    /// <summary>
    /// Revoking the record under a live owner must be detected by its heartbeat:
    /// owner mode stops instead of serving on without a lease.
    /// </summary>
    [Fact]
    public async Task HeartbeatLoss_StopsOwnerMode()
    {
        await WaitForCleanPortAsync();

        var runtime = StartRuntime(LeaseTimingEnv);
        Assert.Equal(runtime.Process.Id, await WaitForDashboardAsync());

        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(20);
        while (DateTime.UtcNow < deadline)
        {
            // Repeat because the owner's next heartbeat may still write back the
            // old record if it read it just before this replacement.
            await File.WriteAllTextAsync(LeaseFilePath, """{"leases":[]}""");
            await Task.Delay(200);
            if ((await FullLogsAsync()).Contains("was not renewed; stopping owner mode", StringComparison.Ordinal))
            {
                break;
            }
        }

        Assert.Contains("was not renewed; stopping owner mode", await FullLogsAsync());
        Assert.False(runtime.Process.HasExited, "MCP stdio must survive the loss of owner mode.");
        await GracefulStopAsync(runtime);
    }

    /// <summary>
    /// A heartbeat lost during startup must not enter app.RunAsync with an
    /// already-cancelled owner token: that surfaces as "Hosting failed to start".
    /// </summary>
    [Fact]
    public async Task HeartbeatLossDuringStartup_DoesNotFaultKestrelBind()
    {
        await WaitForCleanPortAsync();

        var env = new Dictionary<string, string>(LeaseTimingEnv)
        {
            ["ELING_DASHBOARD_LEASE_TTL_MS"] = "1000",
            ["ELING_DASHBOARD_HEARTBEAT_MS"] = "250",
            ["ELING_TEST_SLOW_AUDIT_MS"] = "6000"
        };
        var runtime = StartRuntime(env);

        var startupDeadline = DateTime.UtcNow + TimeSpan.FromSeconds(15);
        while (DateTime.UtcNow < startupDeadline
               && !(await FullLogsAsync()).Contains("Audit rebuild delayed", StringComparison.Ordinal))
        {
            await Task.Delay(100);
        }
        Assert.Contains("Audit rebuild delayed", await FullLogsAsync());

        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(15);
        while (DateTime.UtcNow < deadline)
        {
            // Repeat because the owner's next heartbeat may still write back the
            // old record if it read it just before this replacement.
            await File.WriteAllTextAsync(LeaseFilePath, """{"leases":[]}""");
            await Task.Delay(200);
            if ((await FullLogsAsync()).Contains("was not renewed; stopping owner mode", StringComparison.Ordinal))
            {
                break;
            }
        }

        Assert.Contains("was not renewed; stopping owner mode", await FullLogsAsync());
        await Task.Delay(1000);
        Assert.DoesNotContain("Hosting failed to start", await FullLogsAsync());
        Assert.False(runtime.Process.HasExited, "MCP stdio must survive a heartbeat loss during startup.");
        await GracefulStopAsync(runtime);
    }

    /// <summary>
    /// The heartbeat must be running before the deliberately slow audit rebuild.
    /// With a 1 s TTL, a 4 s hard grace and a 6 s rebuild, an owner that waited
    /// until startup finished before starting its heartbeat would lose the lease
    /// to the waiting peer before Kestrel ever bound.
    /// </summary>
    [Fact]
    public async Task HeartbeatStartsBeforeSlowAuditRebuild()
    {
        await WaitForCleanPortAsync();

        var env = new Dictionary<string, string>(LeaseTimingEnv)
        {
            // 1 s TTL, 4 s hard grace; the 6 s rebuild outlasts both, so only a
            // live heartbeat can keep the lease through startup.
            ["ELING_DASHBOARD_LEASE_TTL_MS"] = "1000",
            ["ELING_DASHBOARD_HEARTBEAT_MS"] = "250",
            ["ELING_TEST_SLOW_AUDIT_MS"] = "6000"
        };
        var owner = StartRuntime(env);
        var ownerDeadline = DateTime.UtcNow + TimeSpan.FromSeconds(15);
        while (DateTime.UtcNow < ownerDeadline
               && (await LeaseStore.ReadAsync(TestProcesses.TestDashboardPort))?.ProcessId != owner.Process.Id)
        {
            await Task.Delay(100);
        }

        Assert.Equal(owner.Process.Id,
            (await LeaseStore.ReadAsync(TestProcesses.TestDashboardPort))?.ProcessId);
        // A peer is required: it is the one that sweeps an expired lease. With
        // no heartbeat during the rebuild, the peer would steal ownership here.
        var peer = StartRuntime(env);

        using var patientClient = new HttpClient(new EnvelopeTestHandler { InnerHandler = new HttpClientHandler() })
        {
            Timeout = TimeSpan.FromSeconds(10),
            BaseAddress = new Uri(TestProcesses.BaseUrl)
        };
        var ownerPid = await TestProcesses.WaitForDashboardPidAsync(patientClient, TimeSpan.FromSeconds(45));
        Assert.True(ownerPid.HasValue, $"Dashboard did not become healthy. Runtime stderr:\n{DumpDiagnostics()}");
        Assert.Equal(owner.Process.Id, ownerPid!.Value);
        Assert.DoesNotContain("was not renewed; stopping owner mode", await FullLogsAsync());
        await Task.WhenAll(GracefulStopAsync(owner), GracefulStopAsync(peer));
    }

    /// <summary>
    /// The port must not wait for the audit index: with a rebuild far longer
    /// than the wait below, only a background rebuild can answer in time.
    /// </summary>
    [Fact]
    public async Task DashboardAnswers_WhileTheAuditIndexIsStillRebuilding()
    {
        await WaitForCleanPortAsync();

        var env = new Dictionary<string, string>(LeaseTimingEnv)
        {
            ["ELING_TEST_SLOW_AUDIT_MS"] = "300000"
        };
        var owner = StartRuntime(env);

        using var client = new HttpClient(new EnvelopeTestHandler { InnerHandler = new HttpClientHandler() })
        {
            Timeout = TimeSpan.FromSeconds(10),
            BaseAddress = new Uri(TestProcesses.BaseUrl)
        };
        var ownerPid = await TestProcesses.WaitForDashboardPidAsync(client, TimeSpan.FromSeconds(45));

        Assert.True(ownerPid.HasValue, $"Dashboard waited for the audit rebuild. Runtime stderr:\n{DumpDiagnostics()}");
        Assert.DoesNotContain("Audit index rebuilt", await FullLogsAsync());
        await GracefulStopAsync(owner);
    }

    /// <summary>
    /// Source-level guard for the lease-based ownership design: the HTTP host
    /// must never fall back to polling the port for availability. PortMonitor.cs
    /// stays in the tree for now, but no code path in HttpLoop may call it.
    /// </summary>
    [Fact]
    public void HttpLoop_DoesNotReferenceWaitForPortFreeAsync()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (var i = 0; i < 12 && dir is not null; i++, dir = dir.Parent)
        {
            if (!File.Exists(Path.Combine(dir.FullName, "Eling.slnx"))) continue;

            var source = File.ReadAllText(Path.Combine(
                dir.FullName, "src", "backend", "Eling.Backend", "Bootstrap", "HttpLoop.cs"));
            Assert.DoesNotContain("WaitForPortFreeAsync", source);
            return;
        }

        throw new InvalidOperationException("Repo root (Eling.slnx) not found from test output.");
    }
}
