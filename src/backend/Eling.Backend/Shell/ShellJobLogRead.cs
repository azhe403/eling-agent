namespace Eling.Backend.Shell;

/// <summary>One read of a job log, before the job's identity is attached.</summary>
internal sealed record ShellJobLogRead(
    string[] Lines,
    bool Truncated,
    long NextOffset);
