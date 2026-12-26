using System;
using System.Collections.Generic;
using System.Linq;

namespace Eling.Desktop.Services;

/// <summary>
/// The variables that would send a sign-in to another place than the user's own
/// profile: a tool that started Eling can have exported its own folder, key or server.
/// </summary>
public static class ClaudeEnvironment
{
    public const string Prefix = "CLAUDE";

    public static readonly IReadOnlyList<string> ApiVariables = ["ANTHROPIC_API_KEY", "ANTHROPIC_AUTH_TOKEN", "ANTHROPIC_BASE_URL"];

    /// <summary>The variables of this process a new one must not inherit, each with null, which removes it.</summary>
    public static Dictionary<string, string?> Removed() =>
        Environment.GetEnvironmentVariables().Keys.Cast<string>().Where(IsRemoved).ToDictionary(name => name, _ => (string?)null);

    private static bool IsRemoved(string name) =>
        name.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase) || ApiVariables.Contains(name, StringComparer.OrdinalIgnoreCase);
}
