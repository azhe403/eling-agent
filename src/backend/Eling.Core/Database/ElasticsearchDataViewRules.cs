using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace Eling.Core.Database;

/// <summary>
/// The rules a saved data view must pass before the connection keeps it: a pattern is a short comma
/// list of lowercase index patterns, never a system index, date math or a path.
/// </summary>
public static class ElasticsearchDataViewRules
{
    public const int MaxViewsPerConnection = 50;
    public const int MaxPatternLength = 256;
    public const int MaxPartsPerPattern = 16;
    public const int MaxNameLength = 80;

    private static readonly Regex PartPattern = new(@"^[a-z0-9*][a-z0-9._*+-]{0,99}$", RegexOptions.CultureInvariant);

    /// <summary>The views as they are kept: trimmed, the name defaulting to the pattern, the pattern in one canonical form.</summary>
    /// <exception cref="ArgumentException">A view breaks a rule; the message says which.</exception>
    public static IReadOnlyList<ElasticsearchDataView> NormalizeAll(IEnumerable<ElasticsearchDataView>? views)
    {
        var list = (views ?? []).ToList();
        if (list.Count > MaxViewsPerConnection)
        {
            throw new ArgumentException($"at most {MaxViewsPerConnection} data views per connection.");
        }

        return list.Select(Normalize).ToList();
    }

    /// <summary>One view checked and normalized.</summary>
    public static ElasticsearchDataView Normalize(ElasticsearchDataView view)
    {
        var pattern = NormalizePattern(view.Pattern);
        var name = (view.Name ?? "").Trim();
        if (name.Length > MaxNameLength)
        {
            throw new ArgumentException($"a data view name is at most {MaxNameLength} characters.");
        }

        return new ElasticsearchDataView(name.Length == 0 ? pattern : name, pattern);
    }

    /// <summary>The pattern checked part by part; each part is an index name or a wildcard pattern.</summary>
    public static string NormalizePattern(string? pattern)
    {
        var text = (pattern ?? "").Trim();
        if (text.Length == 0) throw new ArgumentException("a data view pattern must not be blank.");
        if (text.Length > MaxPatternLength) throw new ArgumentException($"a data view pattern is at most {MaxPatternLength} characters.");

        var parts = text.Split(',').Select(part => part.Trim()).ToList();
        if (parts.Count > MaxPartsPerPattern) throw new ArgumentException($"a data view pattern lists at most {MaxPartsPerPattern} patterns.");
        foreach (var part in parts)
        {
            if (!PartPattern.IsMatch(part))
            {
                throw new ArgumentException($"'{part}' is not an index pattern: use lowercase letters, digits, '.', '-', '_', '+' and '*'.");
            }

            // A dot-prefixed name is a system index; those stay out of data views, as the list hides them.
            if (part.StartsWith('.')) throw new ArgumentException($"'{part}' is a system index: data views do not take system indices.");
        }

        return string.Join(",", parts);
    }
}
