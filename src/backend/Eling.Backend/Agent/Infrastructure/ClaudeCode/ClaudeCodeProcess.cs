using System.Text;
using System.Threading.Channels;
using CliWrap;
using CliWrap.Buffered;
using Eling.Backend.Agent.Ports;
using Microsoft.Extensions.Logging;

namespace Eling.Backend.Agent.Infrastructure.ClaudeCode;

/// <summary>Starts the program directly, never through a shell.</summary>
public sealed class ClaudeCodeProcess(ILogger<ClaudeCodeProcess> logger) : IClaudeCodeProcess
{
    public Task<ClaudeCodeOutput> RunAsync(string programPath, IReadOnlyList<string> arguments, TimeSpan timeout, CancellationToken ct) =>
        ExecuteAsync(
            programPath,
            arguments,
            timeout,
            async (command, token) =>
            {
                var result = await command.ExecuteBufferedAsync(token);
                return new ClaudeCodeOutput(result.ExitCode, result.StandardOutput);
            },
            ct);

    public Task<ClaudeCodeOutput> AskAsync(
        string programPath,
        IReadOnlyList<string> arguments,
        IReadOnlyList<ClaudeCodeQuestion> questions,
        TimeSpan timeout,
        CancellationToken ct) =>
        ExecuteAsync(
            programPath,
            arguments,
            timeout,
            async (command, token) =>
            {
                var output = new StringBuilder();
                var lines = Channel.CreateUnbounded<string>();
                var result = await command
                    .WithStandardInputPipe(PipeSource.Create((input, inputToken) => SendAsync(input, questions, lines.Reader, inputToken)))
                    .WithStandardOutputPipe(PipeTarget.ToDelegate(line =>
                    {
                        output.AppendLine(line);
                        lines.Writer.TryWrite(line);
                    }))
                    .ExecuteAsync(token);
                return new ClaudeCodeOutput(result.ExitCode, output.ToString());
            },
            ct);

    /// <summary>Claude Code mixes up requests that arrive together, so each one waits for the answer before it.</summary>
    private static async Task SendAsync(Stream input, IReadOnlyList<ClaudeCodeQuestion> questions, ChannelReader<string> lines, CancellationToken ct)
    {
        foreach (var question in questions)
        {
            await input.WriteAsync(Encoding.UTF8.GetBytes(question.Line + "\n"), ct);
            await input.FlushAsync(ct);
            while (!(await lines.ReadAsync(ct)).Contains(question.Id, StringComparison.Ordinal))
            {
            }
        }
    }

    private async Task<ClaudeCodeOutput> ExecuteAsync(
        string programPath,
        IReadOnlyList<string> arguments,
        TimeSpan timeout,
        Func<Command, CancellationToken, Task<ClaudeCodeOutput>> run,
        CancellationToken ct)
    {
        if (ClaudeCodeLocator.FindProblem(programPath) is { } problem)
        {
            throw new InvalidOperationException(problem);
        }

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(timeout);
        try
        {
            var command = Cli.Wrap(programPath)
                .WithArguments(arguments)
                // Not the backend's own folder: Claude Code reads settings from where it starts.
                .WithWorkingDirectory(Path.GetDirectoryName(programPath)!)
                .WithEnvironmentVariables(environment => environment.ClearInheritedClaudeSession())
                .WithValidation(CommandResultValidation.None);
            return await run(command, limit.Token);
        }
        catch (OperationCanceledException ex) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning("Claude Code did not answer within {Seconds} seconds and was stopped", timeout.TotalSeconds);
            throw new TimeoutException("Claude Code did not answer in time.", ex);
        }
    }
}
