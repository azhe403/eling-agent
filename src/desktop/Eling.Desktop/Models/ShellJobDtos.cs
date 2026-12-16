using System;

namespace Eling.Desktop.Models;

/// <summary>
/// One detached shell job as the REST API returns it. The enum fields arrive
/// as strings (Running, Exited, Stopped, Lost; Off, Always, UnlessStopped,
/// OnFailure), exactly as the dashboard client types them.
/// </summary>
public sealed record ShellJobRecordDto
{
    public string Id { get; init; } = "";
    public string Command { get; init; } = "";
    public string WorkingDirectory { get; init; } = "";
    public int Pid { get; init; }
    public string Status { get; init; } = "";
    public DateTimeOffset StartedAt { get; init; }
    public DateTimeOffset? FinishedAt { get; init; }
    public int? ExitCode { get; init; }
    public string? StopReason { get; init; }
    public string? Tag { get; init; }
    public string RestartPolicy { get; init; } = "Off";
}

/// <summary>The read shape of a job log: the tail endpoint and the MCP tool share it.</summary>
public sealed record ShellJobLogTailDto
{
    public string JobId { get; init; } = "";
    public string Status { get; init; } = "";
    public string[] Lines { get; init; } = [];
    public bool Truncated { get; init; }
    public long NextOffset { get; init; }
}
