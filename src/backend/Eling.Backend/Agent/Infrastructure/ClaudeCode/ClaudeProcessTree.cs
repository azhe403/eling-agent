using System.Diagnostics;
using Eling.Backend.Shell;

namespace Eling.Backend.Agent.Infrastructure.ClaudeCode;

/// <summary>
/// A started program with everything it starts, found by its process group and by the marker variable that
/// <paramref name="name"/> is the value of.
/// </summary>
internal sealed class ClaudeProcessTree(string name, ILogger logger) : IDisposable
{
    private readonly ShellProcessGroup _shellGroup = new(logger);
    private int _pid;

    /// <summary>Call right after the start.</summary>
    public void Attach(int pid)
    {
        _pid = pid;
        _shellGroup.Attach(pid);
    }

    /// <summary>Whether the program itself still runs. Its children can outlive it.</summary>
    public bool IsRunning()
    {
        try
        {
            using var process = Process.GetProcessById(_pid);
            return !process.HasExited;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            logger.LogTrace("Process {Pid} has ended ({Reason})", _pid, ex.GetType().Name);
            return false;
        }
    }

    public void End()
    {
        // Elsewhere nothing tells whose group it is, so there it is always ended.
        if (!OperatingSystem.IsLinux() || ClaudeProcessMarker.HasGroupMember(_pid, name, logger))
        {
            _shellGroup.Kill();
        }

        var left = ClaudeProcessMarker.KillAll(name, logger);
        if (left > 0)
        {
            logger.LogInformation("Ended {Count} process(es) that Claude Code left behind", left);
        }
    }

    public void Dispose() => _shellGroup.Dispose();
}
