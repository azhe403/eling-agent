using System.Runtime.InteropServices;
using CliWrap;

namespace Eling.Backend.Shell;

/// <summary>
/// Runs a program so that everything it starts can be ended together, also a background child whose
/// parent has already exited: a process group of its own on Linux and macOS, a job object on Windows.
/// A process that moves itself to another group or session is not covered.
/// </summary>
public sealed class ShellProcessGroup : IDisposable
{
    private const int SigKill = 9;
    private const int NoSuchProcess = 3;

    // macOS has no setsid program, but it has perl.
    private const string PerlPath = "/usr/bin/perl";
    private const string PerlScript = "setpgrp(0, 0); exec { $ARGV[0] } @ARGV; exit 127;";

    private static readonly string? SetsidPath = Array.Find(["/usr/bin/setsid", "/bin/setsid"], File.Exists);

    private readonly string _groupId = Guid.NewGuid().ToString("N");
    private readonly ILogger _shellLogger;
    private int _groupPid;

    public ShellProcessGroup(ILogger logger) => _shellLogger = logger;

    /// <summary>The command that starts <paramref name="program"/> in a group of its own.</summary>
    public static Command Wrap(string program, IReadOnlyList<string> arguments) =>
        Wrap(program, arguments, SetsidPath, File.Exists(PerlPath) ? PerlPath : null);

    internal static Command Wrap(string program, IReadOnlyList<string> arguments, string? setsid, string? perl)
    {
        if (OperatingSystem.IsWindows() || (setsid is null && perl is null))
        {
            return Cli.Wrap(program).WithArguments(arguments);
        }

        return setsid is not null
            ? Cli.Wrap(setsid).WithArguments([program, .. arguments])
            : Cli.Wrap(perl!).WithArguments(["-e", PerlScript, "--", program, .. arguments]);
    }

    /// <summary>Call right after the start; on Windows only later children join the job.</summary>
    public void Attach(int pid)
    {
        _groupPid = pid;
        if (OperatingSystem.IsWindows() && !ShellJobObjects.TryAttach(_groupId, pid))
        {
            _shellLogger.LogWarning("Process {Pid} could not join a job object; stopping it ends only its direct tree", pid);
        }
    }

    /// <summary>Ends every process in the group. Does nothing when they are already gone.</summary>
    public void Kill()
    {
        if (_groupPid <= 0)
        {
            return;
        }

        if (OperatingSystem.IsWindows())
        {
            ShellJobObjects.TryTerminate(_groupId);
            return;
        }

        if (SendSignal(-_groupPid, SigKill) != 0 && Marshal.GetLastPInvokeError() is var error and not NoSuchProcess)
        {
            _shellLogger.LogWarning("Process group {Pid} could not be ended (error {Error})", _groupPid, error);
        }
    }

    /// <summary>Leaves the processes alone: a command that finished may keep a server running.</summary>
    public void Dispose()
    {
        if (OperatingSystem.IsWindows())
        {
            ShellJobObjects.Release(_groupId);
        }
    }

    [DllImport("libc", EntryPoint = "kill", SetLastError = true)]
    private static extern int SendSignal(int pid, int signal);
}
