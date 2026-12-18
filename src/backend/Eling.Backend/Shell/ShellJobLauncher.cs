using System.Collections;
using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Text;
using CliWrap;
using Eling.Core.Shell;
using Microsoft.Extensions.Logging;

namespace Eling.Backend.Shell;

/// <summary>
/// Starts a long-running job as a detached process. Output goes to OS file
/// handles rather than pipes owned by the backend, and the launched shell
/// writes its own exit status to a sidecar file as its last action, so neither
/// the log nor the exit code depends on the launching process staying alive.
/// </summary>
public sealed class ShellJobLauncher
{
    private static readonly ConcurrentDictionary<string, CommandTask<CommandResult>> ShellTasks = new();

    private static readonly string ShellExecutable = OperatingSystem.IsWindows()
        ? Environment.GetEnvironmentVariable("ComSpec") ?? @"C:\Windows\System32\cmd.exe"
        : "/bin/sh";

    private readonly ShellJobStore _shellStore;
    private readonly ILogger<ShellJobLauncher>? _shellLogger;

    public ShellJobLauncher(ShellJobStore store, ILogger<ShellJobLauncher>? logger)
    {
        _shellStore = store;
        _shellLogger = logger;
    }

    public ShellJobRecord Start(
        string command,
        string directory,
        IReadOnlyDictionary<string, string>? environment = null,
        string? tag = null,
        string? restartOf = null,
        bool appendLog = false,
        ShellJobRestartPolicy restartPolicy = ShellJobRestartPolicy.Off)
    {
        var variables = environment ?? new Dictionary<string, string>();
        var id = restartOf ?? Guid.NewGuid().ToString("N");
        var record = restartOf is null
            ? new ShellJobRecord
            {
                Id = id,
                Command = command,
                WorkingDirectory = directory,
                Status = ShellJobStatus.Running,
                StartedAt = DateTimeOffset.UtcNow,
                LogPath = Path.Combine(_shellStore.JobDirectory, $"{id}.log"),
                ExitCodePath = Path.Combine(_shellStore.JobDirectory, $"{id}.exit"),
                Tag = tag,
                RestartPolicy = restartPolicy
            }
            : _shellStore.Get(restartOf) ?? throw new KeyNotFoundException($"Unknown job {restartOf}.");

        // Record before launch: a crash in the gap still leaves a traceable row
        // that reconciliation can resolve to Lost. A supervisor restart reuses
        // the existing row, so one service keeps one record.
        if (restartOf is null)
        {
            _shellStore.Add(record);
        }

        try
        {
            var invocation = WriteScript(id, command, record.LogPath, record.ExitCodePath, appendLog);

            // Windows: a child inherits this host's job object, and a job with
            // KILL_ON_JOB_CLOSE (the dev relay and the desktop host both create
            // one) kills every shell job when it closes. Breakaway makes the job
            // outlive its launcher; a host whose job refuses it falls back to
            // the ordinary child launch below.
            var pid = OperatingSystem.IsWindows()
                ? TryStartBreakaway(invocation, id, directory, variables, _shellStore.JobDirectory, _shellLogger)
                : 0;

            CommandTask<CommandResult>? task = null;
            if (pid <= 0)
            {
                var pidSource = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);

                var cli = Cli.Wrap(invocation.Shell)
                    .WithArguments(invocation.Arguments)
                    .WithWorkingDirectory(directory);
                if (variables.Count > 0)
                {
                    cli = cli.WithEnvironmentVariables(variables.ToDictionary(pair => pair.Key, pair => (string?)pair.Value));
                }

                task = cli
                    .WithStandardOutputPipe(PipeTarget.ToFile(Path.Combine(_shellStore.JobDirectory, $"{id}.stdout")))
                    .WithStandardErrorPipe(PipeTarget.ToFile(Path.Combine(_shellStore.JobDirectory, $"{id}.stderr")))
                    .WithValidation(CommandResultValidation.None)
                    .ExecuteAsync(
                        startInfo => startInfo.CreateNoWindow = true,
                        process => pidSource.TrySetResult(process.Id));

                pid = pidSource.Task.GetAwaiter().GetResult();
            }
            var startTicks = 0L;
            for (var attempt = 0; attempt < 5 && startTicks <= 0; attempt++)
            {
                startTicks = ShellProcessProbe.ReadStartTicks(pid);
                if (startTicks <= 0)
                {
                    Thread.Sleep(20);
                }
            }

            if (startTicks <= 0)
            {
                // No identity means pid-reuse protection cannot work. Fail the
                // launch instead of storing a job we could never stop safely.
                throw new InvalidOperationException(
                    $"Could not read the start ticks of shell job process {pid}.");
            }

            var launched = _shellStore.Update(id, current => current with
            {
                Pid = pid,
                ProcessStartTicks = startTicks,
                // A supervisor restart reuses the row: the previous outcome
                // must not leak into the new run, or the next tick would read
                // it as stopped and start a second process.
                Status = ShellJobStatus.Running,
                StartedAt = restartOf is null ? current.StartedAt : DateTimeOffset.UtcNow,
                FinishedAt = null,
                ExitCode = null,
                StopReason = null,
            });

            // One job object per job: stop and restart can then terminate the
            // whole tree, grandchildren included, in a single call.
            if (OperatingSystem.IsWindows())
            {
                ShellJobObjects.TryAttach(id, pid);
            }

            // Keeping the task alive prevents a finalizer from disposing the
            // child handle while the job is still running. This is not a job
            // registry: the file-backed store remains authoritative.
            // The environment is launch input, not metadata: it is kept beside the
            // log so a restart reruns the job with the same values, and it never
            // travels in an API answer.
            if (variables.Count > 0)
            {
                _shellStore.SaveEnvironment(id, variables);
            }

            if (task is not null)
            {
                ShellTasks[id] = task;
                _ = task.Task.ContinueWith(
                    completed => ShellTasks.TryRemove(id, out _),
                    CancellationToken.None,
                    TaskContinuationOptions.ExecuteSynchronously,
                    TaskScheduler.Default);
            }

            return launched;
        }
        catch (Exception ex)
        {
            _shellLogger?.LogWarning(ex, "Shell job {JobId} could not be launched (pid {Pid})", id, record.Pid);
            return _shellStore.Update(id, current => current with
            {
                Status = ShellJobStatus.Lost,
                FinishedAt = DateTimeOffset.UtcNow
            });
        }
    }

    /// <summary>
    /// Builds the shell invocation that runs the user's command and records its
    /// exit status. stderr is folded into stdout so one file target is enough.
    /// The wrapper never changes the working directory or the command's status.
    /// </summary>
    /// <summary>
    /// Writes a small platform script that runs the command and records its
    /// exit status. A script file keeps the command line free of nested quote
    /// escaping, and the shell itself opens the log so the dashboard can tail
    /// it while the job is running. No pipe is owned by the backend.
    /// </summary>
    private ShellCommandInvocation WriteScript(string id, string command, string logPath, string exitPath, bool append = false)
    {
        var scriptPath = Path.Combine(
            _shellStore.JobDirectory,
            OperatingSystem.IsWindows() ? $"{id}.cmd" : $"{id}.sh");

        var redirect = append ? ">>" : ">";
        string arguments;
        if (OperatingSystem.IsWindows())
        {
            File.WriteAllText(scriptPath,
                $"({command}) {redirect}\"{logPath}\" 2>&1{Environment.NewLine}" +
                $"(echo %ERRORLEVEL%)>\"{exitPath}\"{Environment.NewLine}");
            arguments = $"/c \"\"{scriptPath}\"\"";
            return new ShellCommandInvocation(ShellExecutable, arguments);
        }

        File.WriteAllText(scriptPath,
            $"{{ {command}; }} {redirect}\"{logPath}\" 2>&1{Environment.NewLine}" +
            $"printf '%s' \"$?\" > \"{exitPath}\"{Environment.NewLine}");
        arguments = $"\"{scriptPath}\"";
        return File.Exists("/usr/bin/setsid")
            ? new ShellCommandInvocation("/usr/bin/setsid", $"\"{ShellExecutable}\" {arguments}")
            : new ShellCommandInvocation(ShellExecutable, arguments);
    }

    private const uint CreateBreakawayFromJob = 0x01000000;
    private const uint CreateNoWindow = 0x08000000;
    private const uint CreateUnicodeEnvironment = 0x00000400;
    private const uint StartUseStdHandles = 0x00000100;
    private const uint GenericRead = 0x80000000;
    private const uint GenericWrite = 0x40000000;
    private const uint FileShareReadWrite = 0x00000003;
    private const uint CreateAlways = 2;
    private const uint OpenExisting = 3;
    private const uint FileAttributeNormal = 0x80;
    private const uint HandleFlagInherit = 0x00000001;

    /// <summary>
    /// The Windows creation flags of a shell job: outside the host's job object,
    /// no console window, and a Unicode environment block. Internal so the
    /// regression test can pin the breakaway bit.
    /// </summary>
    internal const uint WindowsCreationFlags =
        CreateBreakawayFromJob | CreateNoWindow | CreateUnicodeEnvironment;

    /// <summary>
    /// Starts the job's shell outside this host's job object and returns its
    /// pid, or 0 when the process could not be created so the caller falls back.
    /// </summary>
    /// <remarks>
    /// The child is a plain process of this host - same working directory,
    /// environment and file redirection - except that it is not placed in the
    /// inherited job. Nothing here waits for it: the exit sidecar written by
    /// the script stays the only completion record.
    /// </remarks>
    private static int TryStartBreakaway(
        ShellCommandInvocation invocation,
        string id,
        string directory,
        IReadOnlyDictionary<string, string> variables,
        string jobDirectory,
        ILogger<ShellJobLauncher>? logger)
    {
        var stdin = IntPtr.Zero;
        var stdout = IntPtr.Zero;
        var stderr = IntPtr.Zero;
        var environment = IntPtr.Zero;
        try
        {
            stdin = OpenInheritableFile("NUL", forWrite: false);
            stdout = OpenInheritableFile(Path.Combine(jobDirectory, $"{id}.stdout"), forWrite: true);
            stderr = OpenInheritableFile(Path.Combine(jobDirectory, $"{id}.stderr"), forWrite: true);
            if (stdin == IntPtr.Zero || stdout == IntPtr.Zero || stderr == IntPtr.Zero)
            {
                logger?.LogDebug("Shell job {JobId} breakaway launch skipped: a standard handle could not be opened.", id);
                return 0;
            }

            environment = BuildEnvironmentBlock(variables);
            var startup = new StartupInfo
            {
                cb = Marshal.SizeOf<StartupInfo>(),
                dwFlags = (int)StartUseStdHandles,
                hStdInput = stdin,
                hStdOutput = stdout,
                hStdError = stderr
            };

            // CreateProcess may overwrite the command line buffer, hence StringBuilder.
            var commandLine = new StringBuilder($"\"{invocation.Shell}\" {invocation.Arguments}");
            if (!CreateProcessW(
                    invocation.Shell,
                    commandLine,
                    IntPtr.Zero,
                    IntPtr.Zero,
                    true, // bInheritHandles: the script's own file handles
                    WindowsCreationFlags,
                    environment,
                    directory,
                    ref startup,
                    out var process))
            {
                logger?.LogWarning(
                    "Shell job {JobId} could not break away from this host's job object (error {Error}); launching as an ordinary child.",
                    id, Marshal.GetLastWin32Error());
                return 0;
            }

            CloseHandle(process.hThread);
            CloseHandle(process.hProcess);
            return process.dwProcessId;
        }
        catch (Exception ex)
        {
            logger?.LogWarning(ex, "Shell job {JobId} breakaway launch failed; launching as an ordinary child.", id);
            return 0;
        }
        finally
        {
            foreach (var handle in new[] { stdin, stdout, stderr })
            {
                if (handle != IntPtr.Zero)
                {
                    CloseHandle(handle);
                }
            }

            if (environment != IntPtr.Zero)
            {
                Marshal.FreeHGlobal(environment);
            }
        }
    }

    /// <summary>A file handle the child can inherit, or zero when it cannot be opened.</summary>
    private static IntPtr OpenInheritableFile(string path, bool forWrite)
    {
        var handle = CreateFileW(
            path,
            forWrite ? GenericWrite : GenericRead,
            FileShareReadWrite,
            IntPtr.Zero,
            forWrite ? CreateAlways : OpenExisting,
            FileAttributeNormal,
            IntPtr.Zero);
        if (handle == new IntPtr(-1))
        {
            return IntPtr.Zero;
        }

        if (!SetHandleInformation(handle, HandleFlagInherit, HandleFlagInherit))
        {
            CloseHandle(handle);
            return IntPtr.Zero;
        }

        return handle;
    }

    /// <summary>
    /// The inherited environment with the job's own variables merged over it,
    /// as the double-null-terminated Unicode block CreateProcess expects. The
    /// block is the only place those values go - never a command line.
    /// </summary>
    private static IntPtr BuildEnvironmentBlock(IReadOnlyDictionary<string, string> overrides)
    {
        var merged = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (DictionaryEntry entry in Environment.GetEnvironmentVariables())
        {
            if (entry.Key is string key && entry.Value is string value)
            {
                merged[key] = value;
            }
        }

        foreach (var pair in overrides)
        {
            merged[pair.Key] = pair.Value;
        }

        var builder = new StringBuilder();
        foreach (var pair in merged)
        {
            builder.Append(pair.Key).Append('=').Append(pair.Value).Append('\0');
        }

        builder.Append('\0');
        return Marshal.StringToHGlobalUni(builder.ToString());
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct StartupInfo
    {
        public int cb;
        public string? lpReserved;
        public string? lpDesktop;
        public string? lpTitle;
        public int dwX;
        public int dwY;
        public int dwXSize;
        public int dwYSize;
        public int dwXCountChars;
        public int dwYCountChars;
        public int dwFillAttribute;
        public int dwFlags;
        public short wShowWindow;
        public short cbReserved2;
        public IntPtr lpReserved2;
        public IntPtr hStdInput;
        public IntPtr hStdOutput;
        public IntPtr hStdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInformation
    {
        public IntPtr hProcess;
        public IntPtr hThread;
        public int dwProcessId;
        public int dwThreadId;
    }

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CreateProcessW(
        string? lpApplicationName,
        StringBuilder lpCommandLine,
        IntPtr lpProcessAttributes,
        IntPtr lpThreadAttributes,
        bool bInheritHandles,
        uint dwCreationFlags,
        IntPtr lpEnvironment,
        string? lpCurrentDirectory,
        ref StartupInfo lpStartupInfo,
        out ProcessInformation lpProcessInformation);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateFileW(
        string lpFileName,
        uint dwDesiredAccess,
        uint dwShareMode,
        IntPtr lpSecurityAttributes,
        uint dwCreationDisposition,
        uint dwFlagsAndAttributes,
        IntPtr hTemplateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetHandleInformation(IntPtr hObject, uint dwMask, uint dwFlags);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);
}
