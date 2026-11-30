namespace Eling.Backend.Shell;

/// <summary>Shell and argument vector for one detached job, named instead of a tuple.</summary>
public sealed record ShellCommandInvocation(
    string Shell,
    string Arguments);
