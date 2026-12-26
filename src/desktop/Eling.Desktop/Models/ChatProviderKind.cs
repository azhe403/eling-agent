namespace Eling.Desktop.Models;

/// <summary>The provider kinds of the backend contract. A missing or unknown kind is an API provider.</summary>
public static class ChatProviderKind
{
    public const string Api = "api";
    public const string ClaudeCode = "claude-code";

    public static string Label(string? kind) => kind == ClaudeCode ? "Claude Code" : "API";
}
