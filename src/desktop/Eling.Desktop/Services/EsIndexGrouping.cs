using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using Eling.Desktop.Models;

namespace Eling.Desktop.Services;

/// <summary>
/// The index list's date folding and search, as pure functions: the dashboard's es-browser
/// module does the same, so both clients group the same way.
/// </summary>
public static class EsIndexGrouping
{
    // The year must be 19xx or 20xx, so a version such as 7.17.0 never reads as a date.
    // The last group of each pattern is the rollover number, when the name carries one.
    private static readonly Regex FullDate = new(@"(?<!\d)((?:19|20)\d{2})([.-])(\d{2})\2(\d{2})(-\d{6})?(?!\d)", RegexOptions.CultureInvariant);
    private static readonly Regex CompactDate = new(@"(?<!\d)((?:19|20)\d{2})(\d{2})(\d{2})(-\d{6})?(?!\d)", RegexOptions.CultureInvariant);
    private static readonly Regex MonthOnly = new(@"(?<!\d)((?:19|20)\d{2})([.-])(\d{2})(-\d{6})?(?![.\d])", RegexOptions.CultureInvariant);

    /// <summary>
    /// Reads the date of an index name: the key writes the date as its format (membership), the
    /// label writes it as "*", and the date is the digits. A month or day out of range is no date.
    /// </summary>
    public static bool TryParseDate(string name, out string key, out string date, out string label)
    {
        key = name;
        date = "";
        label = name;
        var full = FullDate.Match(name);
        if (full.Success)
        {
            var separator = full.Groups[2].Value;
            return Accept(name, full, full.Groups[1].Value, full.Groups[3].Value, full.Groups[4].Value,
                "yyyy" + separator + "MM" + separator + "dd", full.Groups[5].Success, out key, out date, out label);
        }

        var compact = CompactDate.Match(name);
        if (compact.Success)
        {
            return Accept(name, compact, compact.Groups[1].Value, compact.Groups[2].Value, compact.Groups[3].Value,
                "yyyyMMdd", compact.Groups[4].Success, out key, out date, out label);
        }

        var month = MonthOnly.Match(name);
        if (month.Success)
        {
            var separator = month.Groups[2].Value;
            return Accept(name, month, month.Groups[1].Value, month.Groups[3].Value, null,
                "yyyy" + separator + "MM", month.Groups[4].Success, out key, out date, out label);
        }

        return false;
    }

    /// <summary>
    /// The list folded: indices that share one membership key form a family, shown as one
    /// data-view row; a lone index stays plain unless <paramref name="foldSingles"/> is set.
    /// </summary>
    public static IReadOnlyList<EsIndexEntry> Group(IEnumerable<EsIndexDto> indices, bool foldSingles = false)
    {
        var families = new Dictionary<string, List<EsIndexDto>>(StringComparer.Ordinal);
        var labels = new Dictionary<string, string>(StringComparer.Ordinal);
        var entries = new List<EsIndexEntry>();
        foreach (var index in indices)
        {
            if (!TryParseDate(index.Name, out var key, out _, out var label))
            {
                entries.Add(new EsIndexEntry { Key = index.Name, Label = index.Name, Indices = [index], IsGroup = false });
                continue;
            }

            if (!families.TryGetValue(key, out var family))
            {
                family = [];
                families[key] = family;
                labels[key] = label;
            }

            family.Add(index);
        }

        foreach (var pair in families)
        {
            if (pair.Value.Count == 1 && !foldSingles)
            {
                entries.Add(new EsIndexEntry { Key = pair.Value[0].Name, Label = pair.Value[0].Name, Indices = [pair.Value[0]], IsGroup = false });
                continue;
            }

            var newestFirst = pair.Value
                .OrderByDescending(index => DateOf(index.Name), StringComparer.Ordinal)
                .ThenByDescending(index => index.Name, StringComparer.Ordinal)
                .ToList();
            entries.Add(new EsIndexEntry { Key = pair.Key, Label = labels[pair.Key], Indices = newestFirst, IsGroup = true });
        }

        return entries.OrderBy(entry => entry.Label, StringComparer.Ordinal).ThenBy(entry => entry.Key, StringComparer.Ordinal).ToList();
    }

    /// <summary>The indices whose name contains the query, ignoring case; an empty query keeps all.</summary>
    public static IReadOnlyList<EsIndexDto> Filter(IEnumerable<EsIndexDto> indices, string query)
    {
        var needle = query.Trim();
        return needle.Length == 0
            ? indices.ToList()
            : indices.Where(index => index.Name.Contains(needle, StringComparison.OrdinalIgnoreCase)).ToList();
    }

    /// <summary>The data views whose name or pattern contains the query, ignoring case; an empty query keeps all.</summary>
    public static IReadOnlyList<EsDataViewDto> FilterDataViews(IEnumerable<EsDataViewDto> views, string query)
    {
        var needle = query.Trim();
        return needle.Length == 0
            ? views.ToList()
            : views.Where(view => view.Name.Contains(needle, StringComparison.OrdinalIgnoreCase)
                || view.Pattern.Contains(needle, StringComparison.OrdinalIgnoreCase)).ToList();
    }

    /// <summary>Splits a label around the case-insensitive matches of the query, for highlighting.</summary>
    public static IReadOnlyList<EsNamePart> Highlight(string text, string query)
    {
        var needle = query.Trim();
        if (needle.Length == 0) return [new EsNamePart(text, false)];
        var parts = new List<EsNamePart>();
        var from = 0;
        while (from < text.Length)
        {
            var at = text.IndexOf(needle, from, StringComparison.OrdinalIgnoreCase);
            if (at < 0) break;
            if (at > from) parts.Add(new EsNamePart(text.Substring(from, at - from), false));
            parts.Add(new EsNamePart(text.Substring(at, needle.Length), true));
            from = at + needle.Length;
        }

        if (from < text.Length) parts.Add(new EsNamePart(text.Substring(from), false));
        return parts.Count > 0 ? parts : [new EsNamePart(text, false)];
    }

    private static string DateOf(string name) => TryParseDate(name, out _, out var date, out _) ? date : "";

    private static bool Accept(
        string name,
        Match match,
        string year,
        string month,
        string? day,
        string format,
        bool rollover,
        out string key,
        out string date,
        out string label)
    {
        key = name;
        date = "";
        label = name;
        var monthValue = int.Parse(month, CultureInfo.InvariantCulture);
        var dayValue = day is null ? 1 : int.Parse(day, CultureInfo.InvariantCulture);
        if (monthValue < 1 || monthValue > 12 || dayValue < 1 || dayValue > 31) return false;
        var before = name.Substring(0, match.Index);
        var after = name.Substring(match.Index + match.Length);
        key = before + format + (rollover ? "-NNNNNN" : "") + after;
        label = before + "*" + after;
        date = year + month + (day ?? "");
        return true;
    }
}
