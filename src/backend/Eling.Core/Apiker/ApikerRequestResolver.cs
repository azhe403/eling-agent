using System.Text.RegularExpressions;

namespace Eling.Core.Apiker;

/// <summary>
/// Applies the effective environment, per-call inputs, and variable
/// substitution to a stored request. Nothing here is persisted.
/// </summary>
public static partial class ApikerRequestResolver
{
    // A single-braced "{name}" is an OpenAPI path parameter; "{{name}}" is a variable.
    [GeneratedRegex(@"(?<!\{)\{([^{}/?#]+)\}(?!\})")]
    private static partial Regex PathParameter();

    [GeneratedRegex(@"^\{\{[^{}]+\}\}$")]
    private static partial Regex UnfilledValue();

    /// <summary>The module and its ancestors, nearest first. A cycle ends the walk.</summary>
    private static List<ApikerModule> ModuleChain(ApikerSnapshot snapshot, string moduleId)
    {
        var chain = new List<ApikerModule>();
        var byId = snapshot.Modules.ToDictionary(m => m.Id, StringComparer.Ordinal);
        var currentId = moduleId;
        while (currentId is not null && byId.TryGetValue(currentId, out var module) && !chain.Contains(module))
        {
            chain.Add(module);
            currentId = module.ParentId;
        }
        return chain;
    }

    /// <summary>Explicit name, then the module default, then the nearest ancestor default.</summary>
    public static ApikerEnvironment? EffectiveEnvironment(ApikerSnapshot snapshot, string moduleId, string? envName)
    {
        var chain = ModuleChain(snapshot, moduleId).Select(m => m.Id).ToList();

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
        IReadOnlyDictionary<string, string>? variables,
        ApikerBodyType? bodyType = null,
        IReadOnlyList<ApikerFormField>? formFields = null)
    {
        ArgumentNullException.ThrowIfNull(request);
        var step = request.Steps.Count > 0 ? request.Steps[0] : new ApikerHttpStep("http", "GET", "", [], null);
        var env = EffectiveEnvironment(snapshot, request.ModuleId, envName);

        var url = FillPath(step.PathOrUrl, variables);
        if (!IsAbsolute(url) && env is not null)
            url = env.BaseUrl.TrimEnd('/') + "/" + url.TrimStart('/');
        url = ApplyQuery(url, query);

        // Weakest first: the outermost module, down to the module itself, then the
        // environment, then the step. A later header replaces an earlier one of the same name.
        // Disabled entries are dropped before merging, so they neither are sent nor shadow a
        // same-named header; a conditional header is dropped the same way unless it applies
        // in the active environment.
        var headers = new List<ApikerHeader>();
        var activeEnvName = env?.Name;
        foreach (var module in ModuleChain(snapshot, request.ModuleId).AsEnumerable().Reverse())
            headers.AddRange(module.Headers?.Where(h => h.Enabled && ApikerHeaderConditions.Applies(h, activeEnvName)) ?? []);
        if (env is not null) headers.AddRange(env.Headers.Where(h => h.Enabled && ApikerHeaderConditions.Applies(h, activeEnvName)));
        headers.AddRange(step.Headers.Where(h => h.Enabled && ApikerHeaderConditions.Applies(h, activeEnvName)));
        headers = LastOfEachName(headers);

        var effectiveBody = body ?? step.Body;
        // An explicit value (run call or preset) replaces the stored one; null keeps it.
        var effectiveBodyType = bodyType ?? step.BodyType;
        var effectiveFields = formFields ?? step.FormFields;
        if (variables is { Count: > 0 })
        {
            url = Substitute(url, variables);
            effectiveBody = effectiveBody is null ? null : Substitute(effectiveBody, variables);
            headers = headers.Select(h => h with { Value = Substitute(h.Value, variables) }).ToList();
            effectiveFields = effectiveFields?
                .Select(field => field with
                {
                    Name = Substitute(field.Name, variables),
                    Value = Substitute(field.Value, variables),
                })
                .ToList();
        }

        // A form body built from fields owns its Content-Type: the urlencoded pairs
        // and the multipart boundary are generated when it is sent, so a stored
        // header (an import often keeps application/json) can only contradict it.
        // The same sendable-field filter the executor applies decides this.
        if (effectiveBodyType is ApikerBodyType.UrlEncoded or ApikerBodyType.Multipart
            && effectiveFields?.Any(f => f.Enabled && !string.IsNullOrWhiteSpace(f.Name)) == true)
        {
            headers = headers
                .Where(h => !string.Equals(h.Name, "Content-Type", StringComparison.OrdinalIgnoreCase))
                .ToList();
        }

        return new ApikerResolvedRequest(DropUnfilledQuery(url), step.Method, headers, effectiveBody,
            effectiveBodyType, effectiveFields);
    }

    private static List<ApikerHeader> LastOfEachName(List<ApikerHeader> headers)
    {
        var result = new List<ApikerHeader>();
        foreach (var header in headers)
        {
            result.RemoveAll(h => string.Equals(h.Name, header.Name, StringComparison.OrdinalIgnoreCase));
            result.Add(header);
        }
        return result;
    }

    private static bool IsAbsolute(string value) =>
        value.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
        value.StartsWith("https://", StringComparison.OrdinalIgnoreCase);

    // Runs on the stored path only, so braces in a base URL or a query value are left alone.
    private static string FillPath(string pathOrUrl, IReadOnlyDictionary<string, string>? variables)
    {
        if (variables is not { Count: > 0 }) return pathOrUrl;
        var at = pathOrUrl.IndexOf('?');
        var path = at < 0 ? pathOrUrl : pathOrUrl[..at];
        var filled = PathParameter().Replace(path, match =>
            variables.TryGetValue(match.Groups[1].Value, out var value) && value.Length > 0
                ? Uri.EscapeDataString(value)
                : match.Value);
        return at < 0 ? filled : filled + pathOrUrl[at..];
    }

    // An imported spec lists every query parameter as "name={{name}}". One that
    // received no value is optional input the caller left out, not text to send.
    private static string DropUnfilledQuery(string url)
    {
        var at = url.IndexOf('?');
        if (at < 0) return url;
        var kept = url[(at + 1)..].Split('&')
            .Where(pair => !UnfilledValue().IsMatch(pair[(pair.IndexOf('=') + 1)..]))
            .ToList();
        return kept.Count == 0 ? url[..at] : url[..(at + 1)] + string.Join('&', kept);
    }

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
