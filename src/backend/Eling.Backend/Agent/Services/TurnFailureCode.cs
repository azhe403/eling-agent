namespace Eling.Backend.Agent.Services;

/// <summary>The codes of the <c>failed</c> event.</summary>
public static class TurnFailureCode
{
    public const string NoProvider = "no_provider";
    public const string ProviderMissing = "provider_missing";
    public const string ClaudeNotInstalled = "claude_not_installed";
    public const string ClaudeNotSignedIn = "claude_not_signed_in";
    public const string ClaudeUsageLimit = "claude_usage_limit";
}
