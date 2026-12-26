namespace Eling.Backend.Agent.Infrastructure.Ai;

/// <summary>Removes an API key from text of a provider, which can repeat the key in its error message.</summary>
public static class SecretText
{
    private const string Mask = "***";

    // Replacing a shorter key would mostly hit ordinary words.
    private const int MinSecretLength = 8;

    public static string Redact(string text, string? secret) =>
        IsIn(text, secret) ? text.Replace(secret!, Mask, StringComparison.Ordinal) : text;

    public static bool IsIn(string text, string? secret) =>
        secret is { Length: >= MinSecretLength } && text.Contains(secret, StringComparison.Ordinal);
}
