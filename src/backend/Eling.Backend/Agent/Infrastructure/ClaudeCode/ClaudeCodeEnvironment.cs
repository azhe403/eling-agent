using CliWrap.Builders;

namespace Eling.Backend.Agent.Infrastructure.ClaudeCode;

/// <summary>
/// Removes what a parent Claude Code session exported, and the API settings that Claude Code would use,
/// and bill, instead of the user's sign-in.
/// </summary>
public static class ClaudeCodeEnvironment
{
    private const string SessionPrefix = "CLAUDE";
    private const string ConfigDirectory = "CLAUDE_CONFIG_DIR";

    /// <summary>They would replace the user's sign-in, or send it to another server.</summary>
    private static readonly string[] ApiVariables = ["ANTHROPIC_API_KEY", "ANTHROPIC_AUTH_TOKEN", "ANTHROPIC_BASE_URL"];

    public static EnvironmentVariablesBuilder ClearInheritedClaudeSession(this EnvironmentVariablesBuilder environment)
    {
        foreach (var name in Environment.GetEnvironmentVariables().Keys.Cast<string>().Where(IsRemoved))
        {
            environment.Set(name, null);
        }

        return environment;
    }

    /// <summary>The config folder stays: it selects where the user is signed in.</summary>
    private static bool IsRemoved(string name) =>
        ApiVariables.Contains(name, StringComparer.OrdinalIgnoreCase)
        || (name.StartsWith(SessionPrefix, StringComparison.OrdinalIgnoreCase)
            && !name.Equals(ConfigDirectory, StringComparison.OrdinalIgnoreCase));
}
