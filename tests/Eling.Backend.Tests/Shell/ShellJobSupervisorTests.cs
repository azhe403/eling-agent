using Eling.Backend.Shell;
using Eling.Core.Scope;
using Eling.Core.Shell;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Eling.Backend.Tests.Shell;

/// <summary>
/// The supervisor is driven by its registry scan, so the tests call
/// <see cref="ShellJobSupervisor.ReconcileOnce"/> directly instead of waiting
/// on the timer: one call is one host start, the next ones are later ticks.
/// </summary>
public sealed class ShellJobSupervisorTests : IDisposable
{
    private static readonly string LongCommand = OperatingSystem.IsWindows()
        ? "ping -n 60 127.0.0.1 >nul"
        : "sleep 60";

    private static readonly string FailingCommand = OperatingSystem.IsWindows()
        ? "cmd /c \"echo crash-line & exit 3\""
        : "sh -c \"echo crash-line; exit 3\"";

    private readonly string _root = Path.Combine(Path.GetTempPath(), $"eling-supervisor-{Guid.NewGuid():N}");
    private readonly string _workspace;
    private readonly ShellJobStore _store;
    private readonly ShellJobLauncher _launcher;
    private readonly ShellGuard _guard;

    public ShellJobSupervisorTests()
    {
        _workspace = Path.Combine(_root, "workspace");
        Directory.CreateDirectory(_workspace);
        var scope = new UserScope(_root);
        _store = new ShellJobStore(scope, new ShellProcessProbe(), NullLogger<ShellJobStore>.Instance);
        _launcher = new ShellJobLauncher(_store, NullLogger<ShellJobLauncher>.Instance);
        var config = new ShellConfigStore(scope, NullLogger<ShellConfigStore>.Instance);
        config.Update(c => c with { Enabled = true });
        _guard = new ShellGuard(config, new ShellSessionRoot(_workspace), NullLogger<ShellGuard>.Instance);
    }

    private ShellJobSupervisor NewSupervisor() =>
        new(_store, _launcher, _guard, NullLogger<ShellJobSupervisor>.Instance);

    private ShellJobRecord Seed(
        string id,
        ShellJobRestartPolicy policy,
        ShellJobStatus status = ShellJobStatus.Stopped,
        string? command = null,
        string? stopReason = null,
        int? exitCode = null,
        int pid = 0)
    {
        var record = new ShellJobRecord
        {
            Id = id,
            Command = command ?? LongCommand,
            WorkingDirectory = _workspace,
            Pid = pid,
            ProcessStartTicks = pid > 0 ? ShellProcessProbe.ReadStartTicks(pid) : 0,
            Status = status,
            StartedAt = DateTimeOffset.UtcNow.AddMinutes(-5),
            FinishedAt = status == ShellJobStatus.Running ? null : DateTimeOffset.UtcNow,
            ExitCode = exitCode,
            StopReason = stopReason,
            LogPath = Path.Combine(_store.JobDirectory, $"{id}.log"),
            ExitCodePath = Path.Combine(_store.JobDirectory, $"{id}.exit"),
            RestartPolicy = policy
        };
        _store.Add(record);
        return record;
    }

    private static async Task<bool> Until(Func<bool> condition)
    {
        for (var attempt = 0; attempt < 100; attempt++)
        {
            if (condition()) return true;
            await Task.Delay(100);
        }

        return condition();
    }

    [Fact]
    public void Always_StartsAStoppedJobOnTheFirstPass()
    {
        Seed("svc", ShellJobRestartPolicy.Always);

        NewSupervisor().ReconcileOnce();

        var current = _store.Get("svc")!;
        Assert.True(
            current.Status == ShellJobStatus.Running,
            $"status={current.Status} pid={current.Pid} ticks={current.ProcessStartTicks} exit={current.ExitCode} stop={current.StopReason}");
        Assert.True(current.Pid > 0);
    }

    [Fact]
    public void UnlessStopped_SkipsAfterAManualStopOnTheFirstPass()
    {
        Seed("svc", ShellJobRestartPolicy.UnlessStopped, stopReason: "stopped-by-user");

        NewSupervisor().ReconcileOnce();

        var current = _store.Get("svc")!;
        Assert.Equal(ShellJobStatus.Stopped, current.Status);
        Assert.Equal(0, current.Pid);
    }

    [Fact]
    public void Always_StartsEvenAfterAManualStopOnTheFirstPass()
    {
        Seed("svc", ShellJobRestartPolicy.Always, stopReason: "stopped-by-user");

        NewSupervisor().ReconcileOnce();

        var current = _store.Get("svc")!;
        Assert.True(
            current.Status == ShellJobStatus.Running,
            $"status={current.Status} pid={current.Pid} ticks={current.ProcessStartTicks} exit={current.ExitCode} stop={current.StopReason}");
        Assert.True(current.Pid > 0);
    }

    [Fact]
    public void OnFailure_IsNotStartedOnTheFirstPass()
    {
        Seed("svc", ShellJobRestartPolicy.OnFailure, status: ShellJobStatus.Exited, exitCode: 1);

        NewSupervisor().ReconcileOnce();

        var current = _store.Get("svc")!;
        Assert.Equal(ShellJobStatus.Exited, current.Status);
        Assert.Equal(0, current.Pid);
    }

    [Fact]
    public void OnFailure_RestartsOnlyAfterANonZeroExit()
    {
        var supervisor = NewSupervisor();
        Seed("svc", ShellJobRestartPolicy.OnFailure, status: ShellJobStatus.Exited, exitCode: 0);
        supervisor.ReconcileOnce();
        supervisor.ReconcileOnce();

        Assert.Equal(ShellJobStatus.Exited, _store.Get("svc")!.Status);

        _store.Update("svc", record => record with { ExitCode = 1 });
        supervisor.ReconcileOnce();

        Assert.Equal(ShellJobStatus.Running, _store.Get("svc")!.Status);
    }

    [Fact]
    public void AdoptsARunningJobWithoutSpawningAnother()
    {
        var pid = Environment.ProcessId;
        Seed("svc", ShellJobRestartPolicy.Always, status: ShellJobStatus.Running, pid: pid);
        var count = _store.List().Count;

        NewSupervisor().ReconcileOnce();

        var current = _store.Get("svc")!;
        Assert.Equal(ShellJobStatus.Running, current.Status);
        Assert.Equal(pid, current.Pid);
        Assert.Equal(count, _store.List().Count);
    }

    [Fact]
    public void ManualStopIsHonoredDuringTheRun()
    {
        var supervisor = NewSupervisor();
        supervisor.ReconcileOnce();
        Seed("svc", ShellJobRestartPolicy.Always, stopReason: "stopped-by-user");

        supervisor.ReconcileOnce();

        var current = _store.Get("svc")!;
        Assert.Equal(ShellJobStatus.Stopped, current.Status);
        Assert.Equal(0, current.Pid);
    }

    [Fact]
    public async Task Always_RestartsACrashedJobInPlaceAndAppendsTheLog()
    {
        var supervisor = NewSupervisor();
        Seed("svc", ShellJobRestartPolicy.Always, command: FailingCommand);
        supervisor.ReconcileOnce();
        var firstPid = _store.Get("svc")!.Pid;
        Assert.True(firstPid > 0);

        Assert.True(await Until(() => _store.Get("svc")!.Status != ShellJobStatus.Running));
        supervisor.ReconcileOnce();

        Assert.True(await Until(() =>
        {
            supervisor.ReconcileOnce();
            return _store.Get("svc")!.Pid != firstPid;
        }));
        var current = _store.Get("svc")!;
        Assert.Equal("svc", current.Id);
        Assert.True(await Until(() =>
        {
            try
            {
                using var stream = new FileStream(current.LogPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                using var reader = new StreamReader(stream);
                return reader.ReadToEnd().Split("crash-line").Length >= 3;
            }
            catch (IOException)
            {
                // The running shell still holds the log open; retry on the next poll.
                return false;
            }
        }));
    }

    [Fact]
    public void Backoff_GrowsAndCaps()
    {
        Assert.Equal(TimeSpan.FromSeconds(1), ShellJobSupervisor.BackoffFor(0));
        Assert.Equal(TimeSpan.FromSeconds(2), ShellJobSupervisor.BackoffFor(1));
        Assert.Equal(TimeSpan.FromSeconds(60), ShellJobSupervisor.BackoffFor(20));
    }

    public void Dispose()
    {
        foreach (var record in _store.List())
        {
            if (record.Status == ShellJobStatus.Running && record.Pid > 0 && record.Pid != Environment.ProcessId)
            {
                try
                {
                    using var process = System.Diagnostics.Process.GetProcessById(record.Pid);
                    process.Kill(entireProcessTree: true);
                    process.WaitForExit(TimeSpan.FromSeconds(5));
                }
                catch (ArgumentException ex)
                {
                    System.Diagnostics.Debug.WriteLine($"supervisor test cleanup: process already gone: {ex.Message}");
                }
            }
        }

        try
        {
            if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
        }
        catch (IOException ex)
        {
            System.Diagnostics.Debug.WriteLine($"supervisor test cleanup: temp root still held, left behind: {ex.Message}");
        }
    }
}
