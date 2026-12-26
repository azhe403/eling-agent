using Eling.Backend.Agent.Infrastructure.ClaudeCode;

namespace Eling.Backend.Agent.Services;

/// <summary>Checks and normalises the values a client sends for a provider.</summary>
public static class ProviderInput
{
    private const int MaxNameLength = 64;

    /// <summary>Trimmed text, or null when there is none.</summary>
    public static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    public static string Name(string? value, IEnumerable<ProviderProfile> others)
    {
        var name = Clean(value) ?? throw new ProviderRequestException("The provider needs a name.");
        if (name.Length > MaxNameLength)
        {
            throw new ProviderRequestException($"The name can have at most {MaxNameLength} characters.");
        }

        return others.Any(other => string.Equals(other.Name, name, StringComparison.OrdinalIgnoreCase))
            ? throw new ProviderRequestException($"There is already a provider named '{name}'.")
            : name;
    }

    public static string? BaseUrl(string? value)
    {
        var baseUrl = Clean(value);
        if (baseUrl is null)
        {
            return null;
        }

        return Uri.TryCreate(baseUrl, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
            ? baseUrl
            : throw new ProviderRequestException("The base URL must be a full address that starts with http:// or https://.");
    }

    /// <summary>A line break or other control character in a key would break the request header it is sent in.</summary>
    public static string? ApiKey(string? value)
    {
        var apiKey = Clean(value);
        return apiKey is not null && apiKey.Any(char.IsControl)
            ? throw new ProviderRequestException("The API key contains a line break or another control character.")
            : apiKey;
    }

    /// <summary>The stored key, but only for the server it was entered for.</summary>
    public static string? KeyFor(ProviderProfile profile, string? baseUrl) =>
        IsSameServer(profile.BaseUrl, baseUrl) ? profile.ApiKey : null;

    private static bool IsSameServer(string? first, string? second) =>
        first == second
        || (Uri.TryCreate(first, UriKind.Absolute, out var one)
            && Uri.TryCreate(second, UriKind.Absolute, out var other)
            && Uri.Compare(one, other, UriComponents.SchemeAndServer, UriFormat.UriEscaped, StringComparison.OrdinalIgnoreCase) == 0);

    public static string? ProgramPath(string? value)
    {
        var path = Clean(value);
        return path is not null && ClaudeCodeLocator.FindProblem(path) is { } problem
            ? throw new ProviderRequestException(problem)
            : path;
    }

    /// <summary>Rejects values that belong to the other kind instead of dropping them silently.</summary>
    public static void EnsureFits(LlmProviderKind kind, string? baseUrl, string? apiKey, string? programPath)
    {
        if (kind == LlmProviderKind.Api && Clean(programPath) is not null)
        {
            throw new ProviderRequestException("A program path belongs to a Claude Code provider, not to an API provider.");
        }

        if (kind == LlmProviderKind.ClaudeCode && (Clean(baseUrl) ?? Clean(apiKey)) is not null)
        {
            throw new ProviderRequestException("A Claude Code provider has no base URL and no API key.");
        }
    }
}
