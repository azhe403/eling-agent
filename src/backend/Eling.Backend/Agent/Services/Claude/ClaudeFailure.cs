using System.Globalization;

namespace Eling.Backend.Agent.Services.Claude;

/// <summary>
/// Turns a failed run into a message with the next step. The texts of Claude Code are only compared,
/// never passed on, because they can name the user's account.
/// </summary>
public static class ClaudeFailure
{
    private static readonly string[] SignInTexts = ["/login", "not logged in", "invalid api key", "oauth token has expired", "authentication_error"];

    private static readonly string[] LimitTexts = ["usage limit", "hit your limit", "session limit", "weekly limit", "limit reached", "out of extra usage", "credit balance"];

    /// <param name="result">The last message; null when there was none.</param>
    /// <param name="errorCode">Why the last request to the model failed, when it did.</param>
    /// <param name="limit">Set when the usage limit refused a request.</param>
    public static AgentTurnException Describe(ClaudeRunFinished? result, string? errorCode, ClaudeLimitReached? limit)
    {
        var text = $"{result?.Text}\n{result?.ErrorText}";
        if (errorCode == "authentication_failed" || result?.ApiStatus == 401 || ContainsAny(text, SignInTexts))
        {
            return NotSignedIn();
        }

        if (limit is not null || errorCode is "rate_limit" or "billing_error" || result?.ApiStatus == 429 || ContainsAny(text, LimitTexts))
        {
            var reset = limit?.ResetsAt is { } time
                ? $" It resets on {time.ToLocalTime().ToString("yyyy-MM-dd 'at' HH:mm", CultureInfo.InvariantCulture)}."
                : string.Empty;
            return new AgentTurnException(
                $"The usage limit of Claude Code is reached.{reset} Try again later, or start a new chat with another provider.",
                TurnFailureCode.ClaudeUsageLimit);
        }

        return new AgentTurnException(errorCode switch
        {
            "oauth_org_not_allowed" or "account_on_hold" => "The account Claude Code is signed in with cannot be used. Run claude in a terminal to see the reason.",
            "model_not_found" => "Claude Code cannot use this model. Choose another one.",
            "overloaded" or "server_error" => "The Claude service is busy or has a problem. Try again in a moment.",
            "max_output_tokens" => "The answer was too long and was cut off by Claude Code. Ask for a shorter one or for a part of it.",
            _ when result is null => "Claude Code ended without a result. Try again; if it happens again, run claude in a terminal to see the reason.",
            _ => "Claude Code ended with an error. Try again; if it happens again, run claude in a terminal to see the reason."
        });
    }

    public static AgentTurnException NotSignedIn() =>
        new("Claude Code is not signed in. Run claude in a terminal and sign in, then try again.", TurnFailureCode.ClaudeNotSignedIn);

    public static AgentTurnException NotInstalled(string problem) => new(problem, TurnFailureCode.ClaudeNotInstalled);

    private static bool ContainsAny(string text, string[] parts) =>
        parts.Any(part => text.Contains(part, StringComparison.OrdinalIgnoreCase));
}
