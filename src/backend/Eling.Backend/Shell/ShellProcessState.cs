namespace Eling.Backend.Shell;

/// <summary>
/// Result of comparing a stored process identity with the live operating
/// system. <see cref="Reused"/> means the pid now belongs to a different
/// process and must never be signalled on behalf of the stored job.
/// </summary>
public enum ShellProcessState
{
    Live,
    Gone,
    Reused
}
