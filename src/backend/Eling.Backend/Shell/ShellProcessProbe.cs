using System.Diagnostics;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Eling.Backend.Shell;

/// <summary>
/// The only bridge from a stored pid to the operating system. Methods are
/// virtual so tests can substitute a probe without mocking <see cref="Process"/>
/// statics; the default implementation uses real processes.
/// </summary>
public class ShellProcessProbe
{
    private readonly ILogger<ShellProcessProbe>? _shellLogger;

    public ShellProcessProbe(ILogger<ShellProcessProbe>? shellLogger = null)
        => _shellLogger = shellLogger;

    public virtual ShellProcessState Check(int pid, long expectedStartTicks)
    {
        if (pid <= 0 || expectedStartTicks <= 0)
        {
            // Without a start tick there is no process identity to compare.
            // Treating it as live would let a recycled pid be signalled.
            return expectedStartTicks <= 0 ? ShellProcessState.Reused : ShellProcessState.Gone;
        }

        try
        {
            using var process = Process.GetProcessById(pid);
            if (process.HasExited)
            {
                return ShellProcessState.Gone;
            }

            if (expectedStartTicks != 0 && ReadStartTicks(pid) != expectedStartTicks)
            {
                return ShellProcessState.Reused;
            }

            return ShellProcessState.Live;
        }
        catch (ArgumentException ex)
        {
            _shellLogger?.LogDebug(ex, "Shell process {Pid} is no longer present", pid);
            return ShellProcessState.Gone;
        }
        catch (InvalidOperationException ex)
        {
            _shellLogger?.LogDebug(ex, "Shell process {Pid} could not be inspected", pid);
            return ShellProcessState.Gone;
        }
    }

    /// <summary>Start ticks of a pid, or zero when the probe is denied.</summary>
    public static long ReadStartTicks(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            return process.StartTime.ToUniversalTime().Ticks;
        }
        catch (Exception ex)
        {
            NullLogger<ShellProcessProbe>.Instance.LogDebug(ex, "Shell start ticks unavailable for {Pid}", pid);
            return 0;
        }
    }

    public virtual void KillTree(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            process.Kill(entireProcessTree: true);
        }
        catch (ArgumentException ex)
        {
            _shellLogger?.LogDebug(ex, "Shell process {Pid} was already gone", pid);
        }
        catch (InvalidOperationException ex)
        {
            _shellLogger?.LogDebug(ex, "Shell process {Pid} could not be killed", pid);
        }
        catch (NotSupportedException ex)
        {
            _shellLogger?.LogWarning(ex, "Shell tree termination is unsupported for {Pid}", pid);
        }
    }
}
