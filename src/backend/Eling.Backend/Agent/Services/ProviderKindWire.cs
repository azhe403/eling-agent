namespace Eling.Backend.Agent.Services;

/// <summary>The names used for provider kinds in the API and in stored files.</summary>
public static class ProviderKindWire
{
    public const string Api = "api";
    public const string ClaudeCode = "claude-code";

    public static LlmProviderKind? Parse(string? kind) => kind switch
    {
        null or Api => LlmProviderKind.Api,
        ClaudeCode => LlmProviderKind.ClaudeCode,
        _ => null
    };

    public static string Format(LlmProviderKind kind) => kind == LlmProviderKind.ClaudeCode ? ClaudeCode : Api;
}
