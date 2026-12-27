using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace Eling.Desktop.Models;

/// <summary>Reads a stored path the way the server does: "{name}" in the path and "{{key}}" as a query value.</summary>
public static partial class ApikerTemplate
{
    public static IReadOnlyList<string> PathParameters(string? template)
    {
        var path = (template ?? "").Split('?')[0];
        return PathParameter().Matches(path).Select(match => match.Groups[1].Value).Distinct().ToList();
    }

    public static IReadOnlyList<ApikerQueryParameter> QueryParameters(string? template)
    {
        var at = template?.IndexOf('?') ?? -1;
        var parameters = new List<ApikerQueryParameter>();
        if (at < 0) return parameters;
        foreach (var pair in template![(at + 1)..].Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var eq = pair.IndexOf('=');
            if (eq < 0) continue;
            var placeholder = Placeholder().Match(pair[(eq + 1)..]);
            if (placeholder.Success) parameters.Add(new ApikerQueryParameter(pair[..eq], placeholder.Groups[1].Value));
        }

        return parameters;
    }

    /// <summary>The path or URL as it will be sent, before the base URL is put in front.</summary>
    public static string PreviewUrl(string? template, ApikerPanelInputs inputs)
    {
        var parts = (template ?? "").Split('?', 2);
        var path = PathParameter().Replace(parts[0], match =>
            inputs.Path.GetValueOrDefault(match.Groups[1].Value) is { } value && value.Trim().Length > 0 ? Uri.EscapeDataString(value) : match.Value);
        var query = new List<string>();
        var placeholders = new HashSet<string>(StringComparer.Ordinal);
        foreach (var pair in parts.Length > 1 ? parts[1].Split('&', StringSplitOptions.RemoveEmptyEntries) : [])
        {
            var eq = pair.IndexOf('=');
            var placeholder = Placeholder().Match(eq < 0 ? "" : pair[(eq + 1)..]);
            if (!placeholder.Success) query.Add(pair);
            else if (placeholders.Add(placeholder.Groups[1].Value)) Add(pair[..eq], placeholder.Groups[1].Value);
        }

        foreach (var name in inputs.Query.Keys.Where(name => !placeholders.Contains(name))) Add(Uri.EscapeDataString(name), name);
        return query.Count == 0 ? path : $"{path}?{string.Join('&', query)}";

        void Add(string label, string key)
        {
            if (!inputs.Off.Contains(key) && inputs.Query.GetValueOrDefault(key) is { Length: > 0 } value) query.Add($"{label}={Uri.EscapeDataString(value)}");
        }
    }

    public static bool IsAbsolute(string? pathOrUrl) =>
        pathOrUrl is not null
        && (pathOrUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
            || pathOrUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase));

    [GeneratedRegex(@"(?<!\{)\{([^{}/?#]+)\}(?!\})")]
    private static partial Regex PathParameter();

    [GeneratedRegex(@"^\{\{([^{}]+)\}\}$")]
    private static partial Regex Placeholder();
}
