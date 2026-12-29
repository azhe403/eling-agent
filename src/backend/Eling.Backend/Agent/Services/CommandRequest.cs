namespace Eling.Backend.Agent.Services;

/// <summary>A command line that waits to run, and the shell that will read it.</summary>
public sealed record CommandRequest(
    string Line,
    ShellDialect Dialect);
