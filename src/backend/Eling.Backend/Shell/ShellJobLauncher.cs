using System.Collections.Concurrent;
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
        bool appendLog = false)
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
                Tag = tag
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
            var pidSource = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);

            var cli = Cli.Wrap(invocation.Shell)
                .WithArguments(invocation.Arguments)
                .WithWorkingDirectory(directory);
            if (variables.Count > 0)
            {
                cli = cli.WithEnvironmentVariables(variables.ToDictionary(pair => pair.Key, pair => (string?)pair.Value));
            }

            var task = cli
                .WithStandardOutputPipe(PipeTarget.ToFile(Path.Combine(_shellStore.JobDirectory, $"{id}.stdout")))
                .WithStandardErrorPipe(PipeTarget.ToFile(Path.Combine(_shellStore.JobDirectory, $"{id}.stderr")))
                .WithValidation(CommandResultValidation.None)
                .ExecuteAsync(
                    startInfo => startInfo.CreateNoWindow = true,
                    process => pidSource.TrySetResult(process.Id));

            var pid = pidSource.Task.GetAwaiter().GetResult();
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

            ShellTasks[id] = task;
            _ = task.Task.ContinueWith(
                completed => ShellTasks.TryRemove(id, out _),
                CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);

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
}
