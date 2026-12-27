namespace Eling.Core.Shell;

/// <summary>
/// Persisted metadata for one detached shell job. The process identity is the
/// pair of <see cref="Pid"/> and <see cref="ProcessStartTicks"/>: a pid alone
/// can be recycled by the operating system after the job exits.
/// </summary>
public sealed record ShellJobRecord
{
    public string Id { get; init; } = "";
    public string Command { get; init; } = "";
    public string WorkingDirectory { get; init; } = "";
    public int Pid { get; init; }

    /// <summary>
    /// Tells two runs of the same pid apart; only meant to be compared. On Linux
    /// it is the kernel's start value since boot, elsewhere (and in rows written
    /// by older versions) the start time in UTC ticks.
    /// </summary>
    public long ProcessStartTicks { get; init; }
    public ShellJobStatus Status { get; init; }
    public DateTimeOffset StartedAt { get; init; }
    public DateTimeOffset? FinishedAt { get; init; }
    public int? ExitCode { get; init; }
    public string LogPath { get; init; } = "";
    public string ExitCodePath { get; init; } = "";
    public string? StopReason { get; init; }

    /// <summary>A free label from the caller, shown in the job list. Never a secret.</summary>
    public string? Tag { get; init; }

    /// <summary>Whether the supervisor starts and restarts this job on its own.</summary>
    public ShellJobRestartPolicy RestartPolicy { get; init; }
}
