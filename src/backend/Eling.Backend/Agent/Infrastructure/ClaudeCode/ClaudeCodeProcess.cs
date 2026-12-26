using CliWrap;
using CliWrap.Buffered;
using Eling.Backend.Agent.Ports;
using Microsoft.Extensions.Logging;

namespace Eling.Backend.Agent.Infrastructure.ClaudeCode;

/// <summary>Starts the program directly, never through a shell.</summary>
public sealed class ClaudeCodeProcess(ILogger<ClaudeCodeProcess> logger) : IClaudeCodeProcess
{
    public async Task<ClaudeCodeOutput> RunAsync(string programPath, IReadOnlyList<string> arguments, TimeSpan timeout, CancellationToken ct)
    {
        if (ClaudeCodeLocator.FindProblem(programPath) is { } problem)
        {
            throw new InvalidOperationException(problem);
        }

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(timeout);
        try
        {
            var result = await Cli.Wrap(programPath)
                .WithArguments(arguments)
                // Not the backend's own folder: Claude Code reads settings from where it starts.
                .WithWorkingDirectory(Path.GetDirectoryName(programPath)!)
                .WithEnvironmentVariables(environment => environment.ClearInheritedClaudeSession())
                .WithValidation(CommandResultValidation.None)
                .ExecuteBufferedAsync(limit.Token);
            return new ClaudeCodeOutput(result.ExitCode, result.StandardOutput);
        }
        catch (OperationCanceledException ex) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning("Claude Code did not answer within {Seconds} seconds and was stopped", timeout.TotalSeconds);
            throw new TimeoutException("Claude Code did not answer in time.", ex);
        }
    }
}
