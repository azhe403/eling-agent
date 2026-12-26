using System.Text.RegularExpressions;
using Eling.Backend.Endpoints;

namespace Eling.Backend.Agent.Services.Claude;

/// <summary>The command line of a turn. It holds no text of the user, because other users can see it.</summary>
public static partial class ClaudeArguments
{
    /// <summary>Without the tools that need Claude Code's own screen or that go on after the turn.</summary>
    private const string Tools = "Bash,Read,Edit,Write,NotebookEdit,Glob,Grep,WebSearch,WebFetch,Task";

    public static IReadOnlyList<string> Build(string configPath, string? systemPromptPath, string? sessionId, string? model)
    {
        List<string> arguments =
        [
            "-p",
            "--output-format", "stream-json",
            "--verbose",
            "--include-partial-messages",
            "--strict-mcp-config",
            "--mcp-config", configPath,
            "--permission-prompt-tool", $"mcp__{ClaudeTurnFiles.ServerName}__{ClaudePermissionEndpoints.ToolName}",
            "--permission-mode", "manual",
            // No settings file is read: one in a repository could run hooks or allow tools.
            "--setting-sources", string.Empty,
            "--tools", Tools
        ];
        if (systemPromptPath is not null)
        {
            arguments.AddRange(["--append-system-prompt-file", systemPromptPath]);
        }

        if (!string.IsNullOrWhiteSpace(model))
        {
            arguments.AddRange(["--model", model]);
        }

        if (sessionId is not null)
        {
            arguments.AddRange(["--resume", sessionId]);
        }

        return arguments;
    }

    /// <summary>A name that starts with a dash would be read as an option.</summary>
    public static bool IsModel(string model) => ModelPattern().IsMatch(model);

    public static bool IsSessionId(string sessionId) => SessionPattern().IsMatch(sessionId);

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9._:/@\[\]-]{0,199}\z")]
    private static partial Regex ModelPattern();

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9_-]{0,99}\z")]
    private static partial Regex SessionPattern();
}
