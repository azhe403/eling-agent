namespace Eling.Core.Apiker;

/// <summary>
/// Opt-in host restriction. Blocked hosts always win; the allow-list is
/// consulted only when restriction is enabled. Bare "*" rules are inert.
/// </summary>
public sealed class ApikerHostPolicy
{
    private readonly bool _restrict;
    private readonly string[] _allowed;
    private readonly string[] _blocked;

    private ApikerHostPolicy(bool restrict, string[] allowed, string[] blocked)
    {
        _restrict = restrict;
        _allowed = allowed;
        _blocked = blocked;
    }

    public static ApikerHostPolicy FromConfig(ApikerConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        static string[] Clean(IEnumerable<ApikerHostRule> rules) => rules
            .Where(r => r is not null && r.Enabled && !string.IsNullOrWhiteSpace(r.Host) && r.Host.Trim() != "*")
            .Select(r => r.Host.Trim().ToLowerInvariant())
            .ToArray();
        return new ApikerHostPolicy(config.RestrictToAllowedHosts, Clean(config.AllowedHosts), Clean(config.BlockedHosts));
    }

    public bool IsBlocked(string host) => Matches(_blocked, host);

    public bool Allows(string host)
    {
        if (IsBlocked(host)) return false;
        return !_restrict || Matches(_allowed, host);
    }

    private static bool Matches(string[] rules, string host)
    {
        var value = host.ToLowerInvariant();
        foreach (var rule in rules)
        {
            if (rule.StartsWith("*.", StringComparison.Ordinal))
            {
                var suffix = rule[1..];
                if (value.EndsWith(suffix, StringComparison.Ordinal) && value.Length > suffix.Length) return true;
            }
            else if (string.Equals(rule, value, StringComparison.Ordinal))
            {
                return true;
            }
        }
        return false;
    }
}
