using System.Text.RegularExpressions;

namespace Eling.Core.Apiker;

/// <summary>Splits a stored path into its path and query rows, under the QueryInPath setting.</summary>
public static partial class ApikerQueryInPath
{
    public const string Keep = "keep";
    public const string Fields = "fields";

    /// <summary>Null when the request is usable; otherwise the reason it is refused.</summary>
    public static string? Validate(ApikerPathViewRequest request) =>
        request.PathOrUrl is null && request.Path is null ? "pathOrUrl or path is required" : null;

    /// <summary>The view of one stored text. Pairs keep their raw encoding, so the text round-trips.</summary>
    public static ApikerPathView View(string pathOrUrl, string setting)
    {
        var questionAt = pathOrUrl.IndexOf('?');
        var pathPart = questionAt < 0 ? pathOrUrl : pathOrUrl[..questionAt];
        var query = questionAt < 0 ? "" : pathOrUrl[(questionAt + 1)..];
        return new ApikerPathView
        {
            PathOrUrl = pathOrUrl,
            Path = setting == Fields ? pathPart : pathOrUrl,
            Params = ParseQuery(query),
        };
    }

    /// <summary>The view of a request that gave either the full text or a path with rows.</summary>
    public static ApikerPathView Apply(ApikerPathViewRequest request, string setting)
    {
        if (request.Path is null) return View(request.PathOrUrl ?? "", setting);
        var rows = request.Params ?? [];
        var pathOrUrl = Compose(request.Path, rows);
        return new ApikerPathView
        {
            PathOrUrl = pathOrUrl,
            Path = setting == Fields ? request.Path : pathOrUrl,
            Params = rows,
        };
    }

    /// <summary>Joins a path and its rows back into one text; no rows means no "?".</summary>
    public static string Compose(string path, IReadOnlyList<ApikerPathParam> rows)
    {
        if (rows.Count == 0) return path;
        var query = string.Join('&', rows.Select(r => r.Value is null ? r.Name : r.Name + "=" + r.Value));
        return path + "?" + query;
    }

    private static IReadOnlyList<ApikerPathParam> ParseQuery(string query)
    {
        if (query.Length == 0) return [];
        return query.Split('&').Select(segment =>
        {
            var equalsAt = segment.IndexOf('=');
            var name = equalsAt < 0 ? segment : segment[..equalsAt];
            var value = equalsAt < 0 ? null : segment[(equalsAt + 1)..];
            return new ApikerPathParam
            {
                Name = name,
                Value = value,
                IsPlaceholder = value is not null && PlaceholderPattern().IsMatch(value),
            };
        }).ToList();
    }

    [GeneratedRegex(@"^\{\{[^{}]+\}\}$")]
    private static partial Regex PlaceholderPattern();
}
