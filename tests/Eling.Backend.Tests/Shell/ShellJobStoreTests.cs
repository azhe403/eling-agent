using Eling.Backend.Shell;
using Eling.Core.Scope;
using Eling.Core.Shell;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Eling.Backend.Tests.Shell;

/// <summary>
/// The registry is shared by the dashboard host and every MCP stdio host, so
/// these tests pin the two properties that make it safe: concurrent writers
/// cannot lose each other's mutations, and a stale running record is resolved
/// from the operating system on read.
/// </summary>
public sealed class ShellJobStoreTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"eling-jobs-{Guid.NewGuid():N}");
    private readonly UserScope _scope;
    private readonly FakeProbe _probe = new();
    private readonly DateTimeOffset _now = DateTimeOffset.Parse("2026-11-30T00:00:00Z");

    public ShellJobStoreTests()
    {
        Directory.CreateDirectory(_root);
        _scope = new UserScope(_root);
    }

    private ShellJobStore NewStore()
        => new(_scope, _probe, NullLogger<ShellJobStore>.Instance, () => _now);

    private string RegistryPath => Path.Combine(_root, "shell-jobs", "registry.json");

    private ShellJobRecord Job(string id, ShellJobStatus status, int pid, DateTimeOffset started)
        => new()
        {
            Id = id,
            Command = "echo hi",
            WorkingDirectory = ".",
            Pid = pid,
            ProcessStartTicks = 123,
            Status = status,
            StartedAt = started,
            LogPath = Path.Combine(_root, $"{id}.log"),
            ExitCodePath = Path.Combine(_root, $"{id}.exit")
        };

    [Fact]
    public void FreshStore_CreatesEmptyRegistry()
    {
        var store = NewStore();

        Assert.Empty(store.List());
        Assert.True(File.Exists(RegistryPath));
    }

    [Fact]
    public void RoundTrip_PersistsEveryRecordField()
    {
        var job = Job("a", ShellJobStatus.Exited, 42, _now) with { FinishedAt = _now, ExitCode = 7, StopReason = "done" };

        NewStore().Add(job);

        Assert.Equal(job, NewStore().Get("a"));
    }

    [Fact]
    public async Task ConcurrentMutations_AreSerializedByLock()
    {
        var first = NewStore();
        var second = NewStore();
        first.Add(Job("b", ShellJobStatus.Stopped, 2, _now));
        var before = File.ReadAllText(RegistryPath);

        await Task.WhenAll(
            Task.Run(() => second.Add(Job("a", ShellJobStatus.Stopped, 1, _now))),
            Task.Run(() => first.Update("b", record => record with { StopReason = "x" })));

        var jobs = NewStore().List();
        Assert.Contains(jobs, record => record.Id == "a");
        Assert.Equal("x", Assert.Single(jobs, record => record.Id == "b").StopReason);
        Assert.NotEqual(before, File.ReadAllText(RegistryPath));
    }

    [Fact]
    public void WriteFailure_LeavesPreviousRegistryIntact()
    {
        var store = NewStore();
        store.Add(Job("a", ShellJobStatus.Stopped, 1, _now));
        var before = File.ReadAllText(RegistryPath);
        var lockPath = Path.Combine(_root, "shell-jobs", "registry.json.lock");

        using var foreignLock = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        Assert.Throws<IOException>(() => store.Add(Job("b", ShellJobStatus.Stopped, 2, _now)));

        Assert.Equal(before, File.ReadAllText(RegistryPath));
    }

    [Fact]
    public void Retention_KeepsAllRunningJobs_EvictsOldestFinished()
    {
        var store = NewStore();
        for (var i = 0; i < 52; i++)
        {
            store.Add(Job($"f{i:00}", ShellJobStatus.Stopped, 100 + i, _now.AddMinutes(i)));
        }
        store.Add(Job("live-a", ShellJobStatus.Running, 900, _now));
        store.Add(Job("live-b", ShellJobStatus.Running, 901, _now));

        var jobs = store.List();

        Assert.Equal(2, jobs.Count(record => record.Status == ShellJobStatus.Running));
        Assert.Equal(50, jobs.Count(record => record.Status == ShellJobStatus.Stopped));
        Assert.DoesNotContain(jobs, record => record.Id == "f00");
        Assert.Contains(jobs, record => record.Id == "f51");
    }

    [Fact]
    public void Read_SeesOtherProcessWriteWithinTheSameTimestampTick()
    {
        var firstHost = NewStore();
        var secondHost = NewStore();
        var registryPath = Path.Combine(_root, "shell-jobs", "registry.json");
        var stampAfterLoad = File.GetLastWriteTimeUtc(registryPath);

        firstHost.Add(Job("a", ShellJobStatus.Stopped, 1, _now));
        // Simulate two writes inside one filesystem timestamp tick.
        File.SetLastWriteTimeUtc(registryPath, stampAfterLoad);

        Assert.NotNull(secondHost.List().SingleOrDefault(job => job.Id == "a"));
    }

    [Fact]
    public void Reconcile_ZeroStartTicks_BecomesLost()
    {
        var store = NewStore();
        store.Add(Job("a", ShellJobStatus.Running, 5, _now) with { ProcessStartTicks = 0 });
        _probe.States[5] = ShellProcessState.Live;

        var loaded = Assert.Single(store.List());

        Assert.Equal(ShellJobStatus.Lost, loaded.Status);
    }

    [Fact]
    public void Reclaim_AfterHostRestart_KeepsLiveJobRunningAndStoppable()
    {
        var firstHost = NewStore();
        var record = Job("a", ShellJobStatus.Running, 77, _now);
        firstHost.Add(record);
        _probe.States[77] = ShellProcessState.Live;

        // A new backend process constructs its own store over the same files.
        var secondHost = NewStore();
        var reclaimed = secondHost.Reclaim();

        var job = Assert.Single(reclaimed);
        Assert.Equal(ShellJobStatus.Running, job.Status);
        Assert.Equal(record.Pid, job.Pid);
        Assert.Equal(record.ProcessStartTicks, job.ProcessStartTicks);
        Assert.Equal(ShellJobStatus.Running, secondHost.Get("a")?.Status);
    }

    [Fact]
    public void Reconcile_LivePid_StaysRunning()
    {
        var store = NewStore();
        store.Add(Job("a", ShellJobStatus.Running, 1, _now));
        _probe.States[1] = ShellProcessState.Live;

        var job = Assert.Single(store.List());

        Assert.Equal(ShellJobStatus.Running, job.Status);
    }

    [Fact]
    public void Reconcile_DeadPidWithExitFile_BecomesExitedWithCode()
    {
        var job = Job("a", ShellJobStatus.Running, 2, _now);
        File.WriteAllText(job.ExitCodePath, "7");
        var store = NewStore();
        store.Add(job);
        _probe.States[2] = ShellProcessState.Gone;

        var loaded = Assert.Single(store.List());

        Assert.Equal(ShellJobStatus.Exited, loaded.Status);
        Assert.Equal(7, loaded.ExitCode);
        Assert.Equal(_now, loaded.FinishedAt);
    }

    [Fact]
    public void Reconcile_DeadPidWithoutExitFile_BecomesLost()
    {
        var store = NewStore();
        store.Add(Job("a", ShellJobStatus.Running, 3, _now));
        _probe.States[3] = ShellProcessState.Gone;

        var loaded = Assert.Single(store.List());

        Assert.Equal(ShellJobStatus.Lost, loaded.Status);
        Assert.Null(loaded.ExitCode);
        Assert.Equal(_now, loaded.FinishedAt);
    }

    [Fact]
    public void Reconcile_ReusedPid_BecomesLost()
    {
        var store = NewStore();
        store.Add(Job("a", ShellJobStatus.Running, 4, _now));
        _probe.States[4] = ShellProcessState.Reused;

        var loaded = Assert.Single(store.List());

        Assert.Equal(ShellJobStatus.Lost, loaded.Status);
    }

    [Fact]
    public void ReadTail_ClampsAndReportsTruncation()
    {
        var job = Job("a", ShellJobStatus.Stopped, 1, _now);
        File.WriteAllLines(job.LogPath, ["one", "two", "three", "four", "five"]);
        var store = NewStore();
        store.Add(job);

        var tail = store.ReadTail("a", 2, 1024);

        Assert.Equal(["four", "five"], tail.Lines);
        Assert.True(tail.Truncated);
        Assert.Equal(ShellJobStatus.Stopped, tail.Status);

        var all = store.ReadTail("a", 2_000, 1_048_576);
        Assert.Equal(5, all.Lines.Length);
        Assert.False(all.Truncated);
    }

    [Fact]
    public async Task Reads_WaitForTheLock_InsteadOfThrowing()
    {
        var store = NewStore();
        var lockPath = RegistryPath + ".lock";
        var held = new ManualResetEventSlim();
        var release = new ManualResetEventSlim();
        var holder = new Thread(() =>
        {
            using var stream = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            held.Set();
            release.Wait(TimeSpan.FromSeconds(10));
        });
        holder.Start();
        Assert.True(held.Wait(TimeSpan.FromSeconds(5)));
        try
        {
            var read = Task.Run(() => store.List());
            // It keeps waiting instead of throwing after the first retries.
            var early = await Task.WhenAny(read, Task.Delay(300));
            Assert.NotSame(read, early);
            release.Set();
            await read.WaitAsync(TimeSpan.FromSeconds(10));
        }
        finally
        {
            release.Set();
            holder.Join();
        }
    }

    [Fact]
    public void Reads_ReportAClearError_WhenTheLockNeverFrees()
    {
        var store = new ShellJobStore(
            _scope, _probe, NullLogger<ShellJobStore>.Instance, () => _now, TimeSpan.FromMilliseconds(150));
        using var locked = new FileStream(
            RegistryPath + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);

        var ex = Assert.Throws<IOException>(() => store.List());

        Assert.Contains("busy", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void LostJobs_AreDroppedAfterThreeDays_OtherFinishedJobsKeepSeven()
    {
        var store = NewStore();
        store.Add(Job("lost-old", ShellJobStatus.Lost, 0, _now.AddDays(-4)) with { FinishedAt = _now.AddDays(-4) });
        store.Add(Job("lost-new", ShellJobStatus.Lost, 0, _now.AddDays(-2)) with { FinishedAt = _now.AddDays(-2) });
        store.Add(Job("exited-old", ShellJobStatus.Exited, 0, _now.AddDays(-4)) with { FinishedAt = _now.AddDays(-4) });

        var ids = store.List().Select(job => job.Id).ToList();

        Assert.DoesNotContain("lost-old", ids);
        Assert.Contains("lost-new", ids);
        Assert.Contains("exited-old", ids);
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    /// <summary>Test seam: no real process is spawned for the store's own tests.</summary>
    private sealed class FakeProbe : ShellProcessProbe
    {
        public Dictionary<int, ShellProcessState> States { get; } = [];

        public override ShellProcessState Check(int pid, long expectedStartTicks)
            => expectedStartTicks <= 0
                ? ShellProcessState.Reused
                : States.TryGetValue(pid, out var state) ? state : ShellProcessState.Live;
    }
}
