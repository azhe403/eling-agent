namespace Eling.Core.Shell;

/// <summary>
/// Lifecycle of a long-running shell job. <see cref="Lost"/> means the process
/// disappeared without leaving an exit-status sidecar, so no exit code can be
/// reported honestly.
/// </summary>
public enum ShellJobStatus
{
    Running,
    Exited,
    Stopped,
    Lost
}
