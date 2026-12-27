using System.Diagnostics;
using System.Globalization;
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
    /// <summary>
    /// Every UTC tick count of a real clock time is above this (the year 2000),
    /// and every kernel start value on Linux, counted from boot, is far below.
    /// </summary>
    private static readonly long EarliestClockTicks = new DateTime(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc).Ticks;

    private static readonly long ClockToleranceTicks = TimeSpan.FromSeconds(5).Ticks;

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

            if (!IsSameStart(pid, expectedStartTicks))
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

    /// <summary>
    /// The value that identifies this run of a pid, or zero when the probe is
    /// denied. On Linux it is the kernel's start value, counted from boot:
    /// <see cref="Process.StartTime"/> is derived there from the clock, so two
    /// backends read slightly different times for the same process. Elsewhere it
    /// is the start time in UTC ticks.
    /// </summary>
    public static long ReadStartTicks(int pid)
    {
        try
        {
            return OperatingSystem.IsLinux()
                ? ParseKernelStart(File.ReadAllText($"/proc/{pid}/stat"))
                : ReadClockTicks(pid);
        }
        catch (Exception ex)
        {
            NullLogger<ShellProcessProbe>.Instance.LogDebug(ex, "Shell start ticks unavailable for {Pid}", pid);
            return 0;
        }
    }

    /// <summary>The start value (field 22) of a <c>/proc/&lt;pid&gt;/stat</c> line.</summary>
    internal static long ParseKernelStart(string stat)
    {
        // The program name (field 2) is in parentheses and may itself contain
        // spaces and parentheses, so counting starts after the last one.
        var fields = stat[(stat.LastIndexOf(')') + 1)..].Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return long.Parse(fields[19], CultureInfo.InvariantCulture);
    }

    private static long ReadClockTicks(int pid)
    {
        using var process = Process.GetProcessById(pid);
        return process.StartTime.ToUniversalTime().Ticks;
    }

    private static bool IsSameStart(int pid, long expectedStartTicks)
    {
        // An older version, which may still run beside this one, stores the clock time on Linux too.
        if (OperatingSystem.IsLinux() && expectedStartTicks >= EarliestClockTicks)
        {
            return Math.Abs(ReadClockTicks(pid) - expectedStartTicks) <= ClockToleranceTicks;
        }

        return ReadStartTicks(pid) == expectedStartTicks;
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
