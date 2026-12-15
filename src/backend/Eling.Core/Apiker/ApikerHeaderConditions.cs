namespace Eling.Core.Apiker;

/// <summary>
/// A header's optional environment condition, evaluated against the ACTIVE
/// environment (the one a run resolves) wherever headers are merged.
///
/// Rules, in order:
/// 1. <c>ExceptInEnvironments</c> matching the active environment: never applied.
/// 2. <c>OnlyInEnvironments</c> is non-empty: applied only when the active
///    environment matches one of it. With no active environment nothing
///    matches, so it is skipped.
/// 3. Otherwise applied everywhere.
/// Each entry matches by its mode - exact (default), contains, starts with or
/// ends with, all case-insensitive - and a blank name never matches. A header
/// with no condition always applies, exactly as before conditions existed.
/// </summary>
public static class ApikerHeaderConditions
{
    /// <summary>Whether the header applies in this environment (null = none active).</summary>
    public static bool Applies(ApikerHeader header, string? environmentName)
    {
        ArgumentNullException.ThrowIfNull(header);
        if (header.ExceptInEnvironments?.Any(entry => Matches(entry, environmentName)) == true) return false;
        var only = header.OnlyInEnvironments;
        return only is not { Count: > 0 } || only.Any(entry => Matches(entry, environmentName));
    }

    /// <summary>Why the header is left out for this environment, or null when it applies.</summary>
    public static string? SkipReason(ApikerHeader header, string? environmentName)
    {
        if (Applies(header, environmentName)) return null;
        var active = environmentName?.Trim();
        if (header.ExceptInEnvironments?.Any(entry => Matches(entry, active)) == true)
            return $"excluded in {active}";
        var names = Format(header.OnlyInEnvironments ?? []);
        return active is { Length: > 0 }
            ? $"only in {names}, not {active}"
            : $"only in {names}, and no environment is active";
    }

    /// <summary>"Local, Internal (ends with)" for the condition editor and messages.</summary>
    public static string Format(IReadOnlyList<ApikerEnvironmentMatch> entries) =>
        string.Join(", ", entries.Select(entry => entry.Mode == ApikerMatchMode.Exact
            ? entry.Name
            : $"{entry.Name} ({ModeLabel(entry.Mode)})"));

    /// <summary>The plain words for a mode, shared by the editor and messages.</summary>
    public static string ModeLabel(ApikerMatchMode mode) => mode switch
    {
        ApikerMatchMode.Contains => "contains",
        ApikerMatchMode.StartsWith => "starts with",
        ApikerMatchMode.EndsWith => "ends with",
        _ => "exact",
    };

    private static bool Matches(ApikerEnvironmentMatch entry, string? environmentName)
    {
        var name = entry.Name?.Trim() ?? "";
        if (name.Length == 0 || environmentName is not { Length: > 0 } given) return false;
        var active = given.Trim();
        return entry.Mode switch
        {
            ApikerMatchMode.Contains => active.Contains(name, StringComparison.OrdinalIgnoreCase),
            ApikerMatchMode.StartsWith => active.StartsWith(name, StringComparison.OrdinalIgnoreCase),
            ApikerMatchMode.EndsWith => active.EndsWith(name, StringComparison.OrdinalIgnoreCase),
            _ => string.Equals(name, active, StringComparison.OrdinalIgnoreCase),
        };
    }
}
