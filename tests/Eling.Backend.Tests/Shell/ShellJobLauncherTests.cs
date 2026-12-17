using System.Diagnostics;
using Eling.Backend.Shell;
using Eling.Core.Scope;
using Eling.Core.Shell;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Eling.Backend.Tests.Shell;

/// <summary>
/// The launcher really starts processes. These tests read the files the
/// detached shell writes, which is the only observable contract that survives
/// the backend process.
/// </summary>
public sealed class ShellJobLauncherTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"eling-launch-{Guid.NewGuid():N}");
    private readonly string _workspace;
    private readonly ShellJobStore _store;
    private readonly ShellProcessProbe _probe = new();
    private readonly ShellJobLauncher _launcher;

    public ShellJobLauncherTests()
    {
        _workspace = Path.Combine(_root, "workspace");
        Directory.CreateDirectory(_workspace);
        var scope = new UserScope(_root);
        _store = new ShellJobStore(scope, _probe, NullLogger<ShellJobStore>.Instance);
        _launcher = new ShellJobLauncher(_store, NullLogger<ShellJobLauncher>.Instance);
    }

    private static string EchoThenSleep => OperatingSystem.IsWindows()
        ? "echo eling-job-first & ping -n 30 127.0.0.1 >nul"
        : "echo eling-job-first; sleep 30";

    private static string PrintWorkingDirectory => OperatingSystem.IsWindows() ? "cd" : "pwd";

    private static string ExitWithSeven => OperatingSystem.IsWindows() ? "cmd /c exit 7" : "sh -c 'exit 7'";

    private static string ReadLog(ShellJobRecord record)
    {
        if (!File.Exists(record.LogPath))
        {
            return "";
        }

        using var stream = new FileStream(record.LogPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    private static string FileShareRead(string path)
    {
        if (!File.Exists(path))
        {
            return "";
        }

        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    private static bool WaitFor(Func<bool> condition, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            if (condition())
            {
                return true;
            }

            Thread.Sleep(50);
        }

        return condition();
    }

    private void Cleanup(ShellJobRecord record)
    {
        if (record.Pid <= 0)
        {
            return;
        }

        try
        {
            _probe.KillTree(record.Pid);
            using var process = Process.GetProcessById(record.Pid);
            process.WaitForExit(TimeSpan.FromSeconds(5));
        }
        catch (InvalidOperationException ex)
        {
            TestLogs.Log("shell launcher test cleanup: child already gone", ex);
        }
        catch (ArgumentException ex)
        {
            TestLogs.Log("shell launcher test cleanup: child already exited", ex);
        }
    }

    [Fact]
    public void LogFile_ExistsBeforeCommandFinishes()
    {
        var record = _launcher.Start(EchoThenSleep, _workspace);
        try
        {
            Assert.True(WaitFor(() => File.Exists(record.LogPath), TimeSpan.FromSeconds(10)));
            Assert.True(WaitFor(() => ReadLog(record).Contains("eling-job-first"), TimeSpan.FromSeconds(10)));
            Assert.Equal(record.Pid, _store.Get(record.Id)?.Pid);
        }
        finally
        {
            Cleanup(record);
        }
    }

    [Fact]
    public void Command_RunsInWorkingDirectory()
    {
        var record = _launcher.Start(PrintWorkingDirectory, _workspace);
        try
        {
            Assert.True(WaitFor(
                () => ReadLog(record)
                    .Contains(_workspace, StringComparison.OrdinalIgnoreCase),
                TimeSpan.FromSeconds(10)));
        }
        finally
        {
            Cleanup(record);
        }
    }

    [Fact]
    public void ExitFile_RecordsNonzeroExit()
    {
        var record = _launcher.Start(ExitWithSeven, _workspace);

        Assert.True(WaitFor(
            () => File.Exists(record.ExitCodePath)
                && !string.IsNullOrWhiteSpace(FileShareRead(record.ExitCodePath)),
            TimeSpan.FromSeconds(10)));
        using (var stream = new FileStream(record.ExitCodePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        using (var reader = new StreamReader(stream))
        {
            Assert.Equal("7", reader.ReadToEnd().Trim());
        }
    }

    [Fact]
    public void LaunchFailure_MarksRecordLost()
    {
        var missing = Path.Combine(_root, "gone");

        var record = _launcher.Start("echo hi", missing);

        Assert.Equal(ShellJobStatus.Lost, _store.Get(record.Id)?.Status);
    }

    [Fact]
    public void DetachedChild_SurvivesLauncherCollection()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var record = _launcher.Start(EchoThenSleep, _workspace);
        try
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            Thread.Sleep(500);

            using var process = Process.GetProcessById(record.Pid);
            Assert.False(process.HasExited);
        }
        finally
        {
            Cleanup(record);
        }
    }

    [Fact]
    public void WindowsLaunchRequestsBreakawayFromTheHostJobObject()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        // A flags check, not an end-to-end proof: a nested job cannot tell the
        // launcher's flag apart from the OS's own nesting rules (a job that
        // allows breakaway lets children escape with or without the flag, and
        // one that refuses it rejects the flag). The real proof is a relay
        // restart, which would kill the running dev server, so the flag is the
        // seam a regression test can hold on to.
        const uint createBreakawayFromJob = 0x01000000;
        Assert.True((ShellJobLauncher.WindowsCreationFlags & createBreakawayFromJob) != 0);
    }

    [Fact]
    public void DevRelayJobAllowsChildBreakaway()
    {
        // The relay's job carries KILL_ON_JOB_CLOSE, so without BREAKAWAY_OK every
        // detached shell job is refused with error 5 and dies with the relay. The
        // flag is the regression this can pin: a restart proof would kill the
        // session running the test, so the relay source is checked instead.
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (var i = 0; i < 12 && dir is not null; i++, dir = dir.Parent)
        {
            if (!File.Exists(Path.Combine(dir.FullName, "Eling.slnx"))) continue;

            var source = File.ReadAllText(Path.Combine(dir.FullName, "scripts", "DevRelay.cs"));
            Assert.Matches(@"LimitFlags\s*=\s*KillOnJobCloseFlag\s*\|\s*BreakawayOkFlag", source);
            return;
        }

        throw new InvalidOperationException("Repo root (Eling.slnx) not found from test output.");
    }

    public void Dispose()
    {
        foreach (var record in _store.List())
        {
            Cleanup(record);
        }

        DeleteRootWithRetry(_root);
    }

    private static void DeleteRootWithRetry(string root)
    {
        for (var attempt = 0; attempt < 10; attempt++)
        {
            try
            {
                if (Directory.Exists(root))
                {
                    Directory.Delete(root, recursive: true);
                }

                return;
            }
            catch (IOException ex) when (attempt < 9)
            {
                TestLogs.Log("shell launcher test cleanup: directory still locked, retrying", ex);
                Thread.Sleep(200);
            }
        }
    }
}
