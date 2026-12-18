using Eling.Backend.Bootstrap;
using Eling.Backend.Shell;
using Eling.Core.Scope;
using Eling.Core.Shell;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Eling.Backend.Tests;

/// <summary>
/// The shell-job home maps the reconcile loop onto the shared job registry:
/// one dashboard-tagged job per repo root, adopted across backend restarts.
/// </summary>
public sealed class ShellJobFrontendProcessHomeTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"eling-dashboard-home-{Guid.NewGuid():N}");
    private readonly string _repoRoot;
    private readonly string _otherRoot;
    private readonly UserScope _scope;
    private readonly FakeProbe _probe = new();
    private readonly ShellJobStore _store;
    private readonly ShellJobLauncher _launcher;
    private readonly DateTimeOffset _now = DateTimeOffset.Parse("2026-12-12T00:00:00Z");

    public ShellJobFrontendProcessHomeTests()
    {
        _repoRoot = Path.Combine(_root, "repo");
        _otherRoot = Path.Combine(_root, "other");
        Directory.CreateDirectory(_repoRoot);
        _scope = new UserScope(_root);
        _store = new ShellJobStore(_scope, _probe, NullLogger<ShellJobStore>.Instance, () => _now);
        _launcher = new ShellJobLauncher(_store, NullLogger<ShellJobLauncher>.Instance);
    }

    private ShellJobFrontendProcessHome NewHome(string? command = null)
        => command is null
            ? new(_store, _launcher, _probe, _repoRoot)
            : new(_store, _launcher, _probe, _repoRoot, command);

    private ShellJobRecord Job(
        string id,
        ShellJobStatus status,
        int pid,
        string? tag = null,
        string? directory = null,
        DateTimeOffset? started = null)
        => new()
        {
            Id = id,
            Command = "pnpm dev:frontend",
            WorkingDirectory = directory ?? _repoRoot,
            Pid = pid,
            ProcessStartTicks = pid > 0 ? 123 : 0,
            Status = status,
            StartedAt = started ?? _now,
            LogPath = Path.Combine(_root, "shell-jobs", $"{id}.log"),
            ExitCodePath = Path.Combine(_root, "shell-jobs", $"{id}.exit"),
            Tag = tag
        };

    [Fact]
    public void Adopt_FindsTheLiveDashboardJob()
    {
        var seeded = _store.Add(Job(
            "a", ShellJobStatus.Running, pid: 42, tag: ShellJobFrontendProcessHome.DashboardTag));
        var home = NewHome();

        home.Adopt(NullLogger.Instance);

        Assert.True(home.IsAlive);
        Assert.Equal(seeded.StartedAt, home.StartedAt);
    }

    [Fact]
    public void Adopt_IgnoresForeignTagAndDirectory()
    {
        _store.Add(Job("a", ShellJobStatus.Running, pid: 42, tag: "something-else"));
        _store.Add(Job(
            "b", ShellJobStatus.Running, pid: 43,
            tag: ShellJobFrontendProcessHome.DashboardTag, directory: _otherRoot));

        var home = NewHome();
        home.Adopt(NullLogger.Instance);

        Assert.False(home.IsAlive);
    }

    [Fact]
    public void Adopt_IgnoresFinishedJobs()
    {
        _store.Add(Job(
            "a", ShellJobStatus.Exited, pid: 42, tag: ShellJobFrontendProcessHome.DashboardTag));

        var home = NewHome();
        home.Adopt(NullLogger.Instance);

        Assert.False(home.IsAlive);
    }

    [Fact]
    public void Start_RecordsDashboardTagAndEnvironment()
    {
        // Long enough to survive the launcher's start-identity read: a command
        // that exits in milliseconds can be gone before it is read, which marks
        // the launch Lost and never writes the environment sidecar.
        var command = OperatingSystem.IsWindows()
            ? "echo %ELING_BACKEND_PORT% & ping -n 30 127.0.0.1 >nul"
            : "echo $ELING_BACKEND_PORT; sleep 30";
        var home = NewHome(command);

        home.Start(4417, NullLogger.Instance);

        var record = Assert.Single(_store.List());
        try
        {
            Assert.Equal(ShellJobFrontendProcessHome.DashboardTag, record.Tag);
            Assert.Equal("4417", _store.ReadEnvironment(record.Id)["ELING_BACKEND_PORT"]);
            Assert.True(WaitForLog(record.LogPath, "4417"));
            Assert.True(home.IsAlive);
        }
        finally
        {
            // This job now outlives the echo, so the test ends it itself.
            ShellJobObjects.TryTerminate(record.Id);
            try
            {
                using var process = System.Diagnostics.Process.GetProcessById(record.Pid);
                process.WaitForExit(TimeSpan.FromSeconds(5));
            }
            catch (ArgumentException ex)
            {
                TestLogs.Log("frontend home test cleanup: job already gone", ex);
            }
        }
    }

    [Fact]
    public void Stop_KillsTheLiveJobAndMarksItStopped()
    {
        _store.Add(Job(
            "a", ShellJobStatus.Running, pid: 42, tag: ShellJobFrontendProcessHome.DashboardTag));
        var home = NewHome();
        home.Adopt(NullLogger.Instance);

        home.Stop(NullLogger.Instance);

        Assert.Equal([42], _probe.KilledPids);
        Assert.Equal(ShellJobStatus.Stopped, _store.Get("a")!.Status);
    }

    [Fact]
    public void Stop_NeverSignalsARecycledPid()
    {
        _store.Add(Job(
            "a", ShellJobStatus.Running, pid: 42, tag: ShellJobFrontendProcessHome.DashboardTag));
        var home = NewHome();
        home.Adopt(NullLogger.Instance);

        _probe.State = ShellProcessState.Reused;
        home.Stop(NullLogger.Instance);

        Assert.Empty(_probe.KilledPids);
    }

    [Fact]
    public void Stop_DoesNothingForAGonePid()
    {
        _store.Add(Job(
            "a", ShellJobStatus.Running, pid: 42, tag: ShellJobFrontendProcessHome.DashboardTag));
        var home = NewHome();
        home.Adopt(NullLogger.Instance);

        _probe.State = ShellProcessState.Gone;
        home.Stop(NullLogger.Instance);

        Assert.Empty(_probe.KilledPids);
    }

    [Fact]
    public void IsWedged_ReadsTheTurbopackFatalFromTheJobLog()
    {
        var record = _store.Add(Job(
            "a", ShellJobStatus.Running, pid: 42, tag: ShellJobFrontendProcessHome.DashboardTag));
        File.WriteAllText(record.LogPath, "FATAL: An unexpected Turbopack error occurred." + Environment.NewLine);
        var home = NewHome();
        home.Adopt(NullLogger.Instance);

        Assert.True(home.IsWedged(NullLogger.Instance));
    }

    [Fact]
    public void IsWedged_IsFalseForAnOrdinaryCompileError()
    {
        var record = _store.Add(Job(
            "a", ShellJobStatus.Running, pid: 42, tag: ShellJobFrontendProcessHome.DashboardTag));
        File.WriteAllText(record.LogPath, "Type error: Cannot find name 'foo'." + Environment.NewLine);
        var home = NewHome();
        home.Adopt(NullLogger.Instance);

        Assert.False(home.IsWedged(NullLogger.Instance));
    }

    [Fact]
    public void ClearBuildCache_RemovesOnlyTheTurbopackDevCache()
    {
        // A hard restart must not throw away the whole .next: the production
        // export and the persistent cache are why a restart used to cold
        // compile every route.
        var next = Path.Combine(_repoRoot, "src", "frontend", "Eling.Dashboard", ".next");
        var turbopack = Path.Combine(next, "dev", "cache", "turbopack");
        Directory.CreateDirectory(turbopack);
        File.WriteAllText(Path.Combine(turbopack, "cache.bin"), "x");
        var staticChunk = Path.Combine(next, "static", "chunks");
        Directory.CreateDirectory(staticChunk);
        File.WriteAllText(Path.Combine(staticChunk, "app.js"), "x");
        var home = NewHome();

        home.ClearBuildCache(NullLogger.Instance);

        Assert.False(Directory.Exists(turbopack));
        Assert.True(File.Exists(Path.Combine(staticChunk, "app.js")));
        Assert.True(Directory.Exists(next));
    }

    [Fact]
    public void ClearBuildCache_FallsBackToTheDevBuildDirectory()
    {
        // No Turbopack cache on disk: clear the dev build half only.
        var next = Path.Combine(_repoRoot, "src", "frontend", "Eling.Dashboard", ".next");
        var devBuild = Path.Combine(next, "dev", "server");
        Directory.CreateDirectory(devBuild);
        var staticChunk = Path.Combine(next, "static", "chunks");
        Directory.CreateDirectory(staticChunk);
        File.WriteAllText(Path.Combine(staticChunk, "app.js"), "x");
        var home = NewHome();

        home.ClearBuildCache(NullLogger.Instance);

        Assert.False(Directory.Exists(Path.Combine(next, "dev")));
        Assert.True(File.Exists(Path.Combine(staticChunk, "app.js")));
    }

    [Fact]
    public void ClearBuildCache_DoesNothingWhenThereIsNoDevBuild()
    {
        var next = Path.Combine(_repoRoot, "src", "frontend", "Eling.Dashboard", ".next");
        var staticChunk = Path.Combine(next, "static", "chunks");
        Directory.CreateDirectory(staticChunk);
        File.WriteAllText(Path.Combine(staticChunk, "app.js"), "x");
        var home = NewHome();

        home.ClearBuildCache(NullLogger.Instance);

        Assert.True(File.Exists(Path.Combine(staticChunk, "app.js")));
    }

    private static bool WaitForLog(string path, string expected)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline)
        {
            if (File.Exists(path))
            {
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                using var reader = new StreamReader(stream);
                if (reader.ReadToEnd().Contains(expected, StringComparison.Ordinal))
                {
                    return true;
                }
            }

            Thread.Sleep(50);
        }

        return false;
    }

    public void Dispose()
    {
        // The job started by the start test exits in milliseconds, but Windows
        // keeps its working directory locked until the process object is gone.
        for (var attempt = 0; attempt < 20; attempt++)
        {
            try
            {
                if (!Directory.Exists(_root)) return;
                Directory.Delete(_root, recursive: true);
                return;
            }
            catch (IOException) when (attempt < 19)
            {
                Thread.Sleep(100);
            }
        }
    }

    /// <summary>Test seam: no real process is inspected or killed.</summary>
    private sealed class FakeProbe : ShellProcessProbe
    {
        public ShellProcessState State { get; set; } = ShellProcessState.Live;

        public List<int> KilledPids { get; } = [];

        public override ShellProcessState Check(int pid, long expectedStartTicks)
            => expectedStartTicks <= 0 ? ShellProcessState.Reused : State;

        public override void KillTree(int pid) => KilledPids.Add(pid);
    }
}
