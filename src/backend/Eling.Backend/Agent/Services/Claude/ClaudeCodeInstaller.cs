using System.Diagnostics;
using CliWrap;
using CliWrap.Builders;
using Eling.Backend.Agent.Infrastructure.ClaudeCode;
using Eling.Backend.Dtos;
using Eling.Backend.Shell;

namespace Eling.Backend.Agent.Services.Claude;

/// <summary>
/// Runs Anthropic's installer on this machine, one at a time. Its text is only shown to the user and never
/// logged, because it can name folders and accounts.
/// </summary>
public sealed class ClaudeCodeInstaller(
    ClaudeCodeLocator locator,
    ClaudeTurnFileStore files,
    ILogger<ClaudeCodeInstaller> logger) : IHostedService, IAsyncDisposable
{
    private const string ClosingMessage = "The installation was stopped, because Eling is closing.";
    private const int NoExitCode = -1;

    private static readonly TimeSpan CheckInterval = TimeSpan.FromMilliseconds(200);

    /// <summary>For the output that is still in the pipe when the installer has ended.</summary>
    private static readonly TimeSpan DrainTime = TimeSpan.FromSeconds(1);

    private readonly Lock _sync = new();
    private readonly CancellationTokenSource _closing = new();
    private ClaudeInstallOutput? _claudeOutput;
    private string _state = ClaudeInstallState.Idle;
    private string _message = "No installation was started.";
    private Task _running = Task.CompletedTask;

    public TimeSpan TimeLimit { get; init; } = TimeSpan.FromMinutes(10);

    public ClaudeInstallView Read()
    {
        lock (_sync)
        {
            return new ClaudeInstallView(_state, _message, _claudeOutput?.Read() ?? string.Empty);
        }
    }

    /// <summary>Starts the installer, unless it is already running.</summary>
    public ClaudeInstallView Start()
    {
        lock (_sync)
        {
            if (_state != ClaudeInstallState.Running)
            {
                _claudeOutput = null;
                if (_closing.IsCancellationRequested)
                {
                    SetState(ClaudeInstallState.Failed, ClosingMessage);
                }
                else if (FindCommand() is { } command)
                {
                    var output = new ClaudeInstallOutput(locator.HomeDirectory);
                    _claudeOutput = output;
                    SetState(ClaudeInstallState.Running, "Claude Code is being installed.");
                    _running = Task.Run(() => InstallAsync(command, output));
                }
            }

            return Read();
        }
    }

    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>Returns when the installer and its children have ended.</summary>
    public async Task StopAsync(CancellationToken cancellationToken)
    {
        Task running;
        lock (_sync)
        {
            _closing.Cancel();
            running = _running;
        }

        await running;
    }

    public async ValueTask DisposeAsync() => await StopAsync(CancellationToken.None);

    /// <summary>Null when a program it needs is missing, which is then the state.</summary>
    private ClaudeInstallCommand? FindCommand()
    {
        if (OperatingSystem.IsWindows())
        {
            return ClaudeInstallCommand.ForWindows(Environment.SystemDirectory);
        }

        var missing = new[] { "bash", "curl" }.Where(name => locator.FindTool(name) is null).ToList();
        if (missing.Count == 0)
        {
            return ClaudeInstallCommand.ForUnix(locator.FindTool("bash")!);
        }

        SetState(
            ClaudeInstallState.Failed,
            $"The installer needs {string.Join(" and ", missing)}, not found on the machine the backend runs on. Install what is missing there and try again.");
        logger.LogInformation("Claude Code installation not started: state={State}", ClaudeInstallState.Failed);
        return null;
    }

    private async Task InstallAsync(ClaudeInstallCommand command, ClaudeInstallOutput output)
    {
        var started = Stopwatch.GetTimestamp();
        var exitCode = NoExitCode;
        var state = ClaudeInstallState.Failed;
        string message;
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(_closing.Token);
        limit.CancelAfter(TimeLimit);
        try
        {
            exitCode = await RunAsync(command, output, limit.Token);
            if (exitCode != 0)
            {
                message = $"The installer ended with exit code {exitCode}. Its output shows the reason.";
            }
            else if (locator.Resolve(null).Path is null)
            {
                message = $"The installer finished, but Claude Code was not found. It was expected at {ClaudeCodeLocator.InstalledPath}. If the output names another place, set the path of the program.";
            }
            else
            {
                state = ClaudeInstallState.Succeeded;
                message = "Claude Code is installed. If it is not signed in yet, run claude in a terminal on the machine the backend runs on.";
            }
        }
        catch (OperationCanceledException ex) when (limit.IsCancellationRequested)
        {
            logger.LogDebug("The Claude Code installer was ended by Eling ({Reason})", ex.GetType().Name);
            message = _closing.IsCancellationRequested
                ? ClosingMessage
                : $"The installation took longer than {TimeLimit.TotalMinutes:0.#} minutes and was stopped.";
        }
        catch (Exception ex)
        {
            logger.LogWarning("The Claude Code installer could not be run ({Reason})", ex.GetType().Name);
            message = "The installer could not be run on the machine the backend runs on.";
        }

        logger.LogInformation(
            "Claude Code installation ended: state={State}, seconds={Seconds:0}, exitCode={ExitCode}",
            state,
            Stopwatch.GetElapsedTime(started).TotalSeconds,
            exitCode);
        lock (_sync)
        {
            SetState(state, message);
        }
    }

    private async Task<int> RunAsync(ClaudeInstallCommand install, ClaudeInstallOutput output, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var folder = files.Create();
        using var tree = new ClaudeProcessTree(folder.Name, logger);
        using var ended = new CancellationTokenSource();
        var running = ShellProcessGroup.Wrap(install.ProgramPath, install.Arguments)
            .WithWorkingDirectory(folder.DirectoryPath)
            .WithEnvironmentVariables(environment => SetVariables(environment, folder.Name))
            // It must not wait for an answer that nobody can give.
            .WithStandardInputPipe(PipeSource.Null)
            .WithStandardOutputPipe(PipeTarget.Create(output.ReadAsync))
            .WithStandardErrorPipe(PipeTarget.Create(output.ReadAsync))
            .WithValidation(CommandResultValidation.None)
            .ExecuteAsync(ct);
        tree.Attach(running.ProcessId);
        await using var stopping = ct.Register(tree.End);
        var watching = EndChildrenAfterwardsAsync(tree, ended.Token);
        try
        {
            return (await running).ExitCode;
        }
        finally
        {
            await ended.CancelAsync();
            await watching;
            tree.End();
        }
    }

    /// <summary>The command counts as running while a child holds its output open, also after the installer itself.</summary>
    private async Task EndChildrenAfterwardsAsync(ClaudeProcessTree tree, CancellationToken ended)
    {
        try
        {
            while (tree.IsRunning())
            {
                await Task.Delay(CheckInterval, ended);
            }

            await Task.Delay(DrainTime, ended);
            tree.End();
        }
        catch (OperationCanceledException) when (ended.IsCancellationRequested)
        {
            logger.LogTrace("The Claude Code installer and its children have ended");
        }
    }

    /// <summary>The installer must use the folder that is searched for the program afterwards.</summary>
    private void SetVariables(EnvironmentVariablesBuilder environment, string name)
    {
        environment.ClearInheritedClaudeSession().Set(ClaudeProcessMarker.VariableName, name);
        if (!OperatingSystem.IsWindows())
        {
            environment.Set("HOME", locator.HomeDirectory).Set("PATH", locator.PathVariable);
        }
    }

    private void SetState(string state, string message)
    {
        _state = state;
        _message = message;
    }
}
