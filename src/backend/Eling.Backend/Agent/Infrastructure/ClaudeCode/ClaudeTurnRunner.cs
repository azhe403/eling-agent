using System.Diagnostics;
using System.Text;
using CliWrap;
using CliWrap.Builders;
using Eling.Backend.Agent.Services.Claude;
using Eling.Backend.Shell;

namespace Eling.Backend.Agent.Infrastructure.ClaudeCode;

/// <summary>
/// Starts the program directly, never through a shell, and ends all of its children in every case. The
/// error output is only counted, because it can name the user's account.
/// </summary>
public sealed class ClaudeTurnRunner(ILogger<ClaudeTurnRunner> logger) : IClaudeTurnRunner
{
    private const string LostSessionText = "No conversation found";
    private const string LoopbackHosts = "127.0.0.1,localhost,::1";
    private const int MaxErrorScan = 64 * 1024;

    private static readonly TimeSpan CheckInterval = TimeSpan.FromMilliseconds(200);

    /// <summary>For the output that is still in the pipe when the program has ended.</summary>
    private static readonly TimeSpan DrainTime = TimeSpan.FromSeconds(1);

    /// <summary>How long a stopped run may take to end its commands and to save its session.</summary>
    public TimeSpan StopTime { get; init; } = TimeSpan.FromSeconds(3);

    /// <summary>How long a run may stay open after its last message.</summary>
    public TimeSpan FinishTime { get; init; } = TimeSpan.FromSeconds(10);

    public async Task<ClaudeTurnExit> RunAsync(ClaudeTurnStart start, Func<string, Task<bool>> onLine, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var interrupt = CancellationTokenSource.CreateLinkedTokenSource(ct);
        using var kill = new CancellationTokenSource();
        using var ended = new CancellationTokenSource();
        using var tree = new ClaudeProcessTree(start.TurnName, logger);
        Exception? failure = null;
        long finishedAt = 0;
        var errorOutput = new ClaudeErrorScanner(LostSessionText, MaxErrorScan);

        var lines = new ClaudeLineReader(ClaudeLineReader.DefaultMaxLength, logger);
        var command = ShellProcessGroup.Wrap(start.ProgramPath, start.Arguments)
            .WithWorkingDirectory(start.Workspace)
            .WithEnvironmentVariables(environment => SetVariables(environment, start.TurnName))
            .WithStandardInputPipe(PipeSource.FromString(start.Message, new UTF8Encoding(false)))
            .WithStandardOutputPipe(PipeTarget.Create((output, token) => lines.ReadAsync(output, HandleLineAsync, token)))
            .WithStandardErrorPipe(PipeTarget.Create(errorOutput.ReadAsync))
            .WithValidation(CommandResultValidation.None);

        // Checked again right here: the file can be gone or replaced since it was found.
        if (ClaudeCodeLocator.FindProblem(start.ProgramPath) is { } problem)
        {
            throw new FileNotFoundException(problem);
        }

        var running = command.ExecuteAsync(kill.Token, interrupt.Token);
        tree.Attach(running.ProcessId);
        await using var stopping = interrupt.Token.Register(() => kill.CancelAfter(StopTime));
        await using var killing = kill.Token.Register(tree.End);
        var watching = WatchAsync();
        var exitCode = -1;
        try
        {
            exitCode = (await running).ExitCode;
        }
        catch (OperationCanceledException ex) when (interrupt.IsCancellationRequested || kill.IsCancellationRequested)
        {
            logger.LogDebug("Claude Code was ended by Eling ({Reason})", ex.GetType().Name);
        }
        finally
        {
            await ended.CancelAsync();
            await watching;
            tree.End();
        }

        logger.LogInformation(
            "Claude Code ended: exitCode={ExitCode}, errorOutputLength={Length}",
            exitCode,
            errorOutput.Length);
        ct.ThrowIfCancellationRequested();
        if (failure is not null)
        {
            throw new InvalidOperationException("The output of Claude Code could not be handled.", failure);
        }

        return new ClaudeTurnExit(exitCode, errorOutput.IsFound);

        async Task HandleLineAsync(string line)
        {
            // The output is read to its end, because the program blocks on a full pipe and cannot stop then.
            if (interrupt.IsCancellationRequested)
            {
                return;
            }

            try
            {
                if (await onLine(line))
                {
                    Interlocked.CompareExchange(ref finishedAt, Stopwatch.GetTimestamp(), 0);
                }
            }
            catch (Exception ex)
            {
                logger.LogInformation("A line of Claude Code could not be handled ({Reason}); the run is stopped", ex.GetType().Name);
                failure = ex;
                await interrupt.CancelAsync();
            }
        }

        // The command counts as running while any child holds its output open, so a child that outlives
        // the program would keep the turn open too.
        async Task WatchAsync()
        {
            try
            {
                while (true)
                {
                    await Task.Delay(CheckInterval, ended.Token);
                    var finished = Interlocked.Read(ref finishedAt);
                    if (!tree.IsRunning())
                    {
                        await Task.Delay(DrainTime, ended.Token);
                        await kill.CancelAsync();
                        return;
                    }

                    if (finished != 0 && Stopwatch.GetElapsedTime(finished) > FinishTime)
                    {
                        logger.LogInformation("Claude Code did not end after its last message and is ended");
                        await kill.CancelAsync();
                        return;
                    }
                }
            }
            catch (OperationCanceledException) when (ended.IsCancellationRequested)
            {
                logger.LogTrace("Claude Code and its children have ended");
            }
        }
    }

    private static void SetVariables(EnvironmentVariablesBuilder environment, string turnName)
    {
        environment.ClearInheritedClaudeSession()
            // Without this, Claude Code gives up on a question the user has not answered yet.
            .Set("CLAUDE_CODE_MCP_TOOL_IDLE_TIMEOUT", ClaudeTurnFiles.PermissionTimeoutMilliseconds.ToString())
            // A command in the background would keep the run open, and it could not be shown.
            .Set("CLAUDE_CODE_DISABLE_BACKGROUND_TASKS", "1")
            // Its memory folder is outside the workspace, and Eling already gives it the user's memories.
            .Set("CLAUDE_CODE_DISABLE_AUTO_MEMORY", "1")
            .Set(ClaudeProcessMarker.VariableName, turnName);

        // A proxy must not get the permission requests, which it could not deliver either.
        foreach (var name in new[] { "NO_PROXY", "no_proxy" })
        {
            var current = Environment.GetEnvironmentVariable(name);
            environment.Set(name, string.IsNullOrWhiteSpace(current) ? LoopbackHosts : $"{current},{LoopbackHosts}");
        }
    }
}
