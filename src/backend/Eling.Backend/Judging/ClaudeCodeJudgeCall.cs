using System.Diagnostics;
using System.Text;
using System.Text.Json;
using CliWrap;
using CliWrap.Buffered;
using Eling.Backend.Agent.Infrastructure.ClaudeCode;
using Eling.Backend.Agent.Services;
using Microsoft.Extensions.Logging;

namespace Eling.Backend.Judging;

/// <summary>
/// Asks the Claude Code program one judge question in isolation: no tools, MCP servers, settings,
/// hooks, project folder or saved session. It is stopped when the timeout passes.
/// </summary>
public sealed class ClaudeCodeJudgeCall(ClaudeCodeLocator locator, ILogger<ClaudeCodeJudgeCall> logger)
{
    public async Task<string> AskAsync(
        ProviderProfile profile,
        string model,
        string systemPrompt,
        string userMessage,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        var program = locator.Resolve(profile.ProgramPath);
        if (program.Path is null)
        {
            throw new InvalidOperationException(program.Problem ?? "Claude Code was not found.");
        }

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(timeout);
        var started = Stopwatch.GetTimestamp();
        try
        {
            var result = await Cli.Wrap(program.Path)
                .WithArguments(ClaudeCodeJudgeArguments.Build(model, systemPrompt))
                // The folder of the program, never a project: Claude Code reads settings from where it starts.
                .WithWorkingDirectory(Path.GetDirectoryName(program.Path)!)
                .WithEnvironmentVariables(environment =>
                {
                    environment.ClearInheritedClaudeSession()
                        .Set("CLAUDE_CODE_DISABLE_AUTO_MEMORY", "1")
                        .Set("CLAUDE_CODE_DISABLE_BACKGROUND_TASKS", "1");
                })
                .WithStandardInputPipe(PipeSource.FromString(userMessage, new UTF8Encoding(false)))
                .WithValidation(CommandResultValidation.None)
                .ExecuteBufferedAsync(limit.Token);

            logger.LogInformation(
                "Claude Code judge call ended: exitCode={ExitCode} after {ElapsedMs} ms",
                result.ExitCode,
                Stopwatch.GetElapsedTime(started).TotalMilliseconds);
            return ParseAnswer(result.StandardOutput);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            // Cancelling the command kills the program; only the timeout is reported.
            logger.LogWarning("Claude Code did not answer the judge within {Seconds} seconds and was stopped", timeout.TotalSeconds);
            throw new TimeoutException("Claude Code did not answer in time.");
        }
    }

    /// <summary>The structured answer of the JSON envelope. Its text is never logged: it can echo memory content.</summary>
    public static string ParseAnswer(string output)
    {
        using var document = JsonDocument.Parse(output);
        var root = document.RootElement;
        if (root.TryGetProperty("is_error", out var isError) && isError.ValueKind == JsonValueKind.True)
        {
            throw new InvalidOperationException("Claude Code reported an error for the judge call.");
        }

        if (root.TryGetProperty("structured_output", out var structured) && structured.ValueKind == JsonValueKind.Object)
        {
            return structured.GetRawText();
        }

        if (root.TryGetProperty("result", out var result) && result.ValueKind == JsonValueKind.String)
        {
            return result.GetString() ?? string.Empty;
        }

        throw new InvalidOperationException("Claude Code gave no answer for the judge call.");
    }
}
