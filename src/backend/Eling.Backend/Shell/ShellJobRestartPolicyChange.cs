using Eling.Core.Shell;

namespace Eling.Backend.Shell;

/// <summary>
/// The one place that reads a restart-policy name and stores it on a job, so
/// the dashboard route and the MCP tool accept the same names and write the same change.
/// </summary>
public static class ShellJobRestartPolicyChange
{
    /// <summary>The accepted names, comma separated, for error messages.</summary>
    public static string Names => string.Join(", ", Enum.GetNames<ShellJobRestartPolicy>());

    /// <summary>
    /// Exact policy name, case-insensitive. Numeric or combined values are
    /// rejected: the enum is a closed set of names, not a bit field.
    /// </summary>
    public static ShellJobRestartPolicy? Parse(string? value)
    {
        var name = value?.Trim();
        if (string.IsNullOrEmpty(name))
        {
            return null;
        }

        foreach (var policy in Enum.GetValues<ShellJobRestartPolicy>())
        {
            if (string.Equals(policy.ToString(), name, StringComparison.OrdinalIgnoreCase))
            {
                return policy;
            }
        }

        return null;
    }

    /// <summary>
    /// Stores the policy. Every status is allowed: the supervisor reads the
    /// policy on its next tick, so a running job picks it up without a restart.
    /// </summary>
    public static ShellJobRecord Apply(ShellJobStore store, string id, ShellJobRestartPolicy policy)
        => store.Update(id, record => record with { RestartPolicy = policy });
}
