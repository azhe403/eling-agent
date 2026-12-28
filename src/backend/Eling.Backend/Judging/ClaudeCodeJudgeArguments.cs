namespace Eling.Backend.Judging;

/// <summary>The command line of one isolated judge call. Each flag closes off one source of context or side effect.</summary>
public static class ClaudeCodeJudgeArguments
{
    /// <remarks>Not <c>--bare</c>: it would stop the subscription sign-in from being read.</remarks>
    public static IReadOnlyList<string> Build(string model, string systemPrompt)
    {
        // A model that starts with a dash would be read as a flag.
        if (model.StartsWith('-'))
        {
            throw new ArgumentException("The model name cannot start with a dash.", nameof(model));
        }

        return
        [
            "--print",
            "--model", model,
            "--output-format", "json",
            "--json-schema", ClaudeJudgeSchema.Json,
            "--system-prompt", systemPrompt,
            // No tools, no MCP servers, and no user or project settings or hooks.
            "--tools", string.Empty,
            "--strict-mcp-config",
            "--setting-sources", string.Empty,
            "--disable-slash-commands",
            "--no-session-persistence",
        ];
    }
}
