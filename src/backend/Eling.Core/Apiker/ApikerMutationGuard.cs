namespace Eling.Core.Apiker;

/// <summary>
/// The mutation guard: an environment flagged
/// <see cref="ApikerEnvironment.BlocksMutations"/> refuses every request that
/// could change state - everything except GET, HEAD and OPTIONS - so a
/// production environment cannot be submitted against by accident.
/// </summary>
public static class ApikerMutationGuard
{
    /// <summary>
    /// True for any method that is not GET, HEAD or OPTIONS. A blank or
    /// unknown method counts as a mutation: it is never sent on the guard's
    /// say-so.
    /// </summary>
    public static bool IsMutation(string? method)
    {
        var name = method?.Trim().ToUpperInvariant();
        return name is not ("GET" or "HEAD" or "OPTIONS");
    }

    /// <summary>
    /// The refusal message when the environment blocks this method, else null.
    /// A null environment (no environment applies) never blocks.
    /// </summary>
    public static string? BlockedReason(ApikerEnvironment? environment, string? method)
    {
        if (environment is null || !environment.BlocksMutations || !IsMutation(method))
        {
            return null;
        }

        var name = string.IsNullOrWhiteSpace(method) ? "(none)" : method.Trim().ToUpperInvariant();
        return $"environment '{environment.Name}' has the mutation guard on: only GET, HEAD and OPTIONS requests can be sent, not {name}.";
    }
}
