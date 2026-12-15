namespace Eling.Core.Apiker;

/// <summary>
/// A header's optional environment condition, evaluated against the ACTIVE
/// environment (the one a run resolves) wherever headers are merged. Names are
/// compared case-insensitively.
///
/// Rules, in order:
/// 1. <c>ExceptInEnvironments</c> containing the active name: never applied.
/// 2. <c>OnlyInEnvironments</c> is non-empty: applied only when the active name
///    is in it. With no active environment nothing matches, so it is skipped.
/// 3. Otherwise applied everywhere.
/// A header with no condition always applies, exactly as before conditions existed.
/// </summary>
public static class ApikerHeaderConditions
{
    /// <summary>Whether the header applies in this environment (null = none active).</summary>
    public static bool Applies(ApikerHeader header, string? environmentName)
    {
        ArgumentNullException.ThrowIfNull(header);
        if (header.ExceptInEnvironments?.Any(name => Matches(name, environmentName)) == true) return false;
        var only = header.OnlyInEnvironments;
        return only is not { Count: > 0 } || only.Any(name => Matches(name, environmentName));
    }

    /// <summary>Why the header is left out for this environment, or null when it applies.</summary>
    public static string? SkipReason(ApikerHeader header, string? environmentName)
    {
        if (Applies(header, environmentName)) return null;
        var active = environmentName?.Trim();
        if (header.ExceptInEnvironments?.Any(name => Matches(name, active)) == true)
            return $"excluded in {active}";
        return active is { Length: > 0 }
            ? $"only in {string.Join(", ", header.OnlyInEnvironments ?? [])}, not {active}"
            : $"only in {string.Join(", ", header.OnlyInEnvironments ?? [])}, and no environment is active";
    }

    private static bool Matches(string candidate, string? environmentName) =>
        environmentName is { Length: > 0 } name
        && string.Equals(candidate.Trim(), name.Trim(), StringComparison.OrdinalIgnoreCase);
}
