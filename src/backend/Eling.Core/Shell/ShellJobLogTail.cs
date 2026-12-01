namespace Eling.Core.Shell;

/// <summary>
/// The read shape shared by the MCP log tool and the dashboard tail endpoint.
/// </summary>
public sealed record ShellJobLogTail(
    string JobId,
    ShellJobStatus Status,
    string[] Lines,
    bool Truncated,
    long NextOffset);
