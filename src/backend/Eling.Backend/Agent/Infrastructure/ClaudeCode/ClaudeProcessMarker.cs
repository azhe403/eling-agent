using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace Eling.Backend.Agent.Infrastructure.ClaudeCode;

/// <summary>
/// Every program of a turn inherits a variable that names the turn. That also finds one that left the
/// process group, for example with setsid. Only Linux lets a program read the variables of others.
/// </summary>
public static class ClaudeProcessMarker
{
    public const string VariableName = "ELING_CLAUDE_TURN";

    private const int GroupFieldAfterName = 2;

    /// <summary>A program can start another one while this looks for them.</summary>
    private const int MaxPasses = 5;

    /// <summary>Ends all programs of the turn, and returns how many there were.</summary>
    public static int KillAll(string turnName, ILogger logger)
    {
        if (!OperatingSystem.IsLinux())
        {
            return 0;
        }

        var killed = new HashSet<int>();
        for (var pass = 0; pass < MaxPasses; pass++)
        {
            var found = Find(turnName, logger).ToList();
            foreach (var pid in found)
            {
                if (KillIfMarked(pid, turnName, logger))
                {
                    killed.Add(pid);
                }
            }

            if (found.Count == 0)
            {
                break;
            }
        }

        return killed.Count;
    }

    /// <summary>
    /// True when a program of the turn is still in this process group. Without one, the number of the group
    /// can already belong to something else.
    /// </summary>
    public static bool HasGroupMember(int groupPid, string turnName, ILogger logger) =>
        Find(turnName, logger).Any(pid => ReadGroup(pid, logger) == groupPid);

    /// <summary>Looks again right before the signal, because a pid can be given to another program.</summary>
    internal static bool KillIfMarked(int pid, string turnName, ILogger logger)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            if (!IsMarked(pid, turnName, logger))
            {
                return false;
            }

            process.Kill();
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception)
        {
            logger.LogDebug(ex, "Process {Pid} of a Claude Code turn could not be ended", pid);
            return false;
        }
    }

    private static IEnumerable<int> Find(string turnName, ILogger logger)
    {
        foreach (var directory in Directory.EnumerateDirectories("/proc"))
        {
            // The variables of a program that has ended but was not collected yet are empty.
            if (int.TryParse(Path.GetFileName(directory), out var pid)
                && pid != Environment.ProcessId
                && IsMarked(pid, turnName, logger))
            {
                yield return pid;
            }
        }
    }

    private static bool IsMarked(int pid, string turnName, ILogger logger)
    {
        try
        {
            return File.ReadAllBytes($"/proc/{pid}/environ").AsSpan().IndexOf(Encoding.UTF8.GetBytes($"{VariableName}={turnName}\0")) >= 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // It has just ended, or belongs to another user, and then it is not one of ours.
            logger.LogTrace("The variables of a process could not be read ({Reason})", ex.GetType().Name);
            return false;
        }
    }

    private static int? ReadGroup(int pid, ILogger logger)
    {
        try
        {
            // The name comes before it in brackets, and can itself hold spaces and brackets.
            var stat = File.ReadAllText($"/proc/{pid}/stat");
            var fields = stat[(stat.LastIndexOf(')') + 1)..].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            return int.Parse(fields[GroupFieldAfterName], CultureInfo.InvariantCulture);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogTrace("The group of a process could not be read ({Reason})", ex.GetType().Name);
            return null;
        }
    }
}
