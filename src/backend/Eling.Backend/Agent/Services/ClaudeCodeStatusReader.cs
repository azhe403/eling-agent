using System.Text.Json;
using System.Text.RegularExpressions;
using Eling.Backend.Agent.Infrastructure.ClaudeCode;
using Eling.Backend.Agent.Ports;
using Eling.Backend.Dtos;

namespace Eling.Backend.Agent.Services;

/// <summary>
/// Asks the installed Claude Code whether it can be used. Its output names the user's account, so only
/// the state, the version and the path are returned, and the output is never logged.
/// </summary>
public sealed partial class ClaudeCodeStatusReader(
    IClaudeCodeProcess process,
    ClaudeCodeLocator locator,
    ILogger<ClaudeCodeStatusReader> logger)
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    /// <summary>The names <c>claude --model</c> accepts besides full model names.</summary>
    public static readonly IReadOnlyList<string> ModelAliases =
        ["default", "best", "fable", "opus", "sonnet", "haiku", "opus[1m]", "sonnet[1m]", "opusplan"];

    public async Task<ProviderStatusView> ReadAsync(bool isSwitchedOn, string? programPath, CancellationToken ct)
    {
        if (!isSwitchedOn)
        {
            return new ProviderStatusView(ProviderStatusState.NotConfigured, "Claude Code is switched off under Chat providers.");
        }

        var program = locator.Resolve(programPath);
        if (program.Path is not { } path)
        {
            return new ProviderStatusView(ProviderStatusState.NotInstalled, program.Problem!);
        }

        string? version = null;
        try
        {
            var versionOutput = await process.RunAsync(path, ["--version"], Timeout, ct);
            version = ReadVersion(versionOutput);
            if (version is null)
            {
                logger.LogWarning("Claude Code gave no version, exit code {ExitCode}", versionOutput.ExitCode);
                return new ProviderStatusView(ProviderStatusState.Error, "The program did not answer like Claude Code.", Path: path);
            }

            var authOutput = await process.RunAsync(path, ["auth", "status"], Timeout, ct);
            return ReadSignedIn(authOutput) switch
            {
                true => new ProviderStatusView(ProviderStatusState.Ok, $"Claude Code {version} is ready.", version, path),
                false => new ProviderStatusView(ProviderStatusState.NotSignedIn, "Claude Code is not signed in. Run claude in a terminal and sign in.", version, path),
                null => new ProviderStatusView(ProviderStatusState.Error, "Claude Code did not report its sign-in state. Update it and try again.", version, path)
            };
        }
        catch (TimeoutException ex)
        {
            logger.LogWarning(ex, "Claude Code status timed out");
            return new ProviderStatusView(ProviderStatusState.Error, "Claude Code did not answer in time.", version, path);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Claude Code could not be started");
            return new ProviderStatusView(ProviderStatusState.Error, "Claude Code could not be started. See the backend log for the reason.", version, path);
        }
    }

    private static string? ReadVersion(ClaudeCodeOutput output)
    {
        var match = VersionPattern().Match(output.StandardOutput);
        return output.ExitCode == 0 && match.Success ? match.Groups[1].Value : null;
    }

    /// <summary>Null when the answer is not understood.</summary>
    private bool? ReadSignedIn(ClaudeCodeOutput output)
    {
        try
        {
            using var json = JsonDocument.Parse(output.StandardOutput);
            if (json.RootElement.ValueKind == JsonValueKind.Object && json.RootElement.TryGetProperty("loggedIn", out var loggedIn))
            {
                return loggedIn.ValueKind switch
                {
                    JsonValueKind.True when output.ExitCode == 0 => true,
                    JsonValueKind.False => false,
                    _ => null
                };
            }
        }
        catch (JsonException ex)
        {
            // Without the exception itself, whose text can quote the output.
            logger.LogWarning("The sign-in state of Claude Code is not JSON ({Reason}), exit code {ExitCode}", ex.GetType().Name, output.ExitCode);
        }

        return null;
    }

    [GeneratedRegex(@"^\s*(\d{1,6}(?:\.\d{1,6}){1,3}(?:-[0-9A-Za-z.]{1,20})?)(?=\s|$)")]
    private static partial Regex VersionPattern();
}
