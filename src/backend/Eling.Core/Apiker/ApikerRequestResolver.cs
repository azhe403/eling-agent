namespace Eling.Core.Apiker;

/// <summary>
/// Applies the effective environment, per-call inputs, and variable
/// substitution to a stored request. Nothing here is persisted.
/// </summary>
public static class ApikerRequestResolver
{
    /// <summary>Explicit name, then the module default, then the nearest ancestor default.</summary>
    public static ApikerEnvironment? EffectiveEnvironment(ApikerSnapshot snapshot, string moduleId, string? envName)
    {
        var chain = new List<string>();
        var byId = snapshot.Modules.ToDictionary(m => m.Id, StringComparer.Ordinal);
        var currentId = moduleId;
        while (currentId is not null && byId.TryGetValue(currentId, out var module))
        {
            chain.Add(currentId);
            currentId = module.ParentId;
        }

        if (envName is not null)
        {
            foreach (var id in chain)
            {
                var named = snapshot.Environments.FirstOrDefault(e =>
                    string.Equals(e.ModuleId, id, StringComparison.Ordinal) &&
                    string.Equals(e.Name, envName, StringComparison.OrdinalIgnoreCase));
                if (named is not null) return named;
            }
        }

        foreach (var id in chain)
        {
            var found = snapshot.Environments.FirstOrDefault(e =>
                string.Equals(e.ModuleId, id, StringComparison.Ordinal) && e.IsDefault);
            if (found is not null) return found;
        }
        return null;
    }

    /// <summary>Produces the request to send from a stored request and per-call inputs.</summary>
    public static ApikerResolvedRequest Resolve(
        ApikerSnapshot snapshot,
        ApikerRequest request,
        string? envName,
        IReadOnlyDictionary<string, string>? query,
        string? body,
        IReadOnlyDictionary<string, string>? variables)
    {
        ArgumentNullException.ThrowIfNull(request);
        var step = request.Steps.Count > 0 ? request.Steps[0] : new ApikerHttpStep("http", "GET", "", [], null);
        var env = EffectiveEnvironment(snapshot, request.ModuleId, envName);

        var url = step.PathOrUrl;
        if (!IsAbsolute(url) && env is not null)
            url = env.BaseUrl.TrimEnd('/') + "/" + url.TrimStart('/');
        url = ApplyQuery(url, query);

        var headers = new List<ApikerHeader>();
        if (env is not null) headers.AddRange(env.Headers);
        headers.AddRange(step.Headers);

        var effectiveBody = body ?? step.Body;
        if (variables is { Count: > 0 })
        {
            url = Substitute(url, variables);
            effectiveBody = effectiveBody is null ? null : Substitute(effectiveBody, variables);
            headers = headers.Select(h => h with { Value = Substitute(h.Value, variables) }).ToList();
        }

        return new ApikerResolvedRequest(url, step.Method, headers, effectiveBody);
    }

    private static bool IsAbsolute(string value) =>
        value.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
        value.StartsWith("https://", StringComparison.OrdinalIgnoreCase);

    private static string ApplyQuery(string url, IReadOnlyDictionary<string, string>? query)
    {
        if (query is null || query.Count == 0) return url;
        var result = url;
        foreach (var pair in query)
        {
            var encoded = Uri.EscapeDataString(pair.Value);
            var placeholder = "{{" + pair.Key + "}}";
            if (result.Contains(placeholder, StringComparison.Ordinal))
            {
                result = result.Replace(placeholder, encoded, StringComparison.Ordinal);
            }
            else
            {
                result += (result.Contains('?') ? "&" : "?") + Uri.EscapeDataString(pair.Key) + "=" + encoded;
            }
        }
        return result;
    }

    private static string Substitute(string value, IReadOnlyDictionary<string, string> variables)
    {
        var result = value;
        foreach (var pair in variables)
            result = result.Replace("{{" + pair.Key + "}}", pair.Value, StringComparison.Ordinal);
        return result;
    }
}
