namespace Eling.Backend.Agent.Services;

/// <summary>Which shell reads a command line; they quote differently.</summary>
public enum ShellDialect
{
    Posix,
    Cmd
}
