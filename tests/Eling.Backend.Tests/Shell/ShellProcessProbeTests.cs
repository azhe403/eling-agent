using System.Diagnostics;
using CliWrap;
using Eling.Backend.Shell;
using Xunit;

namespace Eling.Backend.Tests.Shell;

/// <summary>
/// The probe is the only bridge from a stored pid to the operating system.
/// It uses real child processes: a mock would assert nothing about liveness
/// or about whole-tree termination.
/// </summary>
public sealed class ShellProcessProbeTests
{
    private static ShellProcessProbe NewProbe() => new();

    [Fact]
    public void Check_LiveChild_IsLive()
    {
        using var child = new Child();
        var ticks = ShellProcessProbe.ReadStartTicks(child.Process.Id);
        Assert.True(ticks > 0);

        Assert.Equal(ShellProcessState.Live, NewProbe().Check(child.Process.Id, ticks));
    }

    [Fact]
    public void Check_TerminatedChild_IsGone()
    {
        using var child = new Child();
        var ticks = ShellProcessProbe.ReadStartTicks(child.Process.Id);
        child.Process.Kill(entireProcessTree: true);
        child.Process.WaitForExit();

        Assert.Equal(ShellProcessState.Gone, NewProbe().Check(child.Process.Id, ticks));
    }

    [Fact]
    public void Check_ChangedStartTicks_IsReused()
    {
        using var child = new Child();
        var actual = ShellProcessProbe.ReadStartTicks(child.Process.Id);

        Assert.Equal(ShellProcessState.Reused, NewProbe().Check(child.Process.Id, actual + 1));
    }

    [Fact]
    public void ReadStartTicks_OnLinux_DoesNotDependOnTheClock()
    {
        if (!OperatingSystem.IsLinux()) return;
        using var child = new Child();

        var ticks = ShellProcessProbe.ReadStartTicks(child.Process.Id);

        // A clock time would differ between two backends that read the same process.
        Assert.Equal(ShellProcessProbe.ParseKernelStart(File.ReadAllText($"/proc/{child.Process.Id}/stat")), ticks);
        Assert.True(ticks < child.Process.StartTime.ToUniversalTime().Ticks / 2);
    }

    [Theory]
    [InlineData("42 (sleep) S")]
    [InlineData("42 (a) S 1 (b) S")]
    public void ParseKernelStart_ReadsField22_WhateverTheProgramIsCalled(string start)
    {
        // Fields 4 to 21, the start value, and one more field.
        var line = $"{start} {string.Join(' ', Enumerable.Range(4, 18))} 12815 99\n";

        Assert.Equal(12815, ShellProcessProbe.ParseKernelStart(line));
    }

    [Theory]
    [InlineData(0, ShellProcessState.Live)]
    [InlineData(1_200, ShellProcessState.Live)]
    [InlineData(-1_200, ShellProcessState.Live)]
    [InlineData(60_000, ShellProcessState.Reused)]
    public void Check_ClockTimeOfAnOlderVersion_OnLinux_AllowsASmallDifference(
        int differenceMs,
        ShellProcessState expected)
    {
        if (!OperatingSystem.IsLinux()) return;
        using var child = new Child();
        var stored = child.Process.StartTime.ToUniversalTime().AddMilliseconds(differenceMs).Ticks;

        Assert.Equal(expected, NewProbe().Check(child.Process.Id, stored));
    }

    [Fact]
    public void KillTree_TerminatesTheChild()
    {
        using var child = new Child();

        NewProbe().KillTree(child.Process.Id);
        child.Process.WaitForExit(TimeSpan.FromSeconds(10));

        Assert.True(child.Process.HasExited);
    }

    /// <summary>A long-lived child started through the project's command runner.</summary>
    private sealed class Child : IDisposable
    {
        private readonly CommandTask<CommandResult> _task;

        public Child()
        {
            var pid = 0;
            var command = OperatingSystem.IsWindows()
                ? Cli.Wrap("ping").WithArguments(["-n", "30", "127.0.0.1"])
                : Cli.Wrap("/bin/sh").WithArguments(["-c", "sleep 30"]);

            _task = command
                .WithStandardOutputPipe(PipeTarget.ToDelegate(_ => { }))
                .WithStandardErrorPipe(PipeTarget.ToDelegate(_ => { }))
                .WithValidation(CommandResultValidation.None)
                .ExecuteAsync(_ => { }, configureProcess: process => pid = process.Id);

            if (pid == 0)
            {
                throw new InvalidOperationException("Failed to observe the child process.");
            }

            // CliWrap disposes the Process instance it hands to the callback, so
            // keep a fresh handle for the kill/wait assertions below.
            Process = Process.GetProcessById(pid);
        }

        public Process Process { get; }

        public void Dispose()
        {
            try
            {
                if (!Process.HasExited)
                {
                    Process.Kill(entireProcessTree: true);
                }
            }
            catch (InvalidOperationException ex)
            {
                TestLogs.Log("shell probe test cleanup: child already gone", ex);
            }

            _task.Task.Wait(TimeSpan.FromSeconds(5));
        }
    }
}
