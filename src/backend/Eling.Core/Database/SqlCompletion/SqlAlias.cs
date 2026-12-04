using System.Text.RegularExpressions;

namespace Eling.Core.Database.SqlCompletion;

/// <summary>
/// The alias rules shared by the editor and the agent-facing completion tool.
/// Kept in the core layer so no transport owns the convention.
/// </summary>
public static class SqlAlias
{
    private static readonly HashSet<char> Vowels = ['a', 'e', 'i', 'o', 'u'];

    private static bool IsConsonant(char ch) => char.IsLetter(ch) && !Vowels.Contains(char.ToLowerInvariant(ch));

    public static string BaseAlias(string name)
    {
        var segments = name.Split('_', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0) return string.Empty;

        if (segments.Length == 1)
        {
            var segment = segments[0];
            if (segment.Length <= 3) return segment;
            var rest = new string(segment.Skip(1).Where(IsConsonant).Take(3).ToArray());
            return segment[0] + rest;
        }

        var pieces = new List<string> { segments[0][..1] };
        foreach (var segment in segments.Skip(1))
        {
            pieces.Add(segment.Length <= 3 ? segment : segment[..1]);
        }
        var joined = string.Concat(pieces);

        if (joined.Length == 1 && name.Length >= 2)
        {
            return name[..2] + name[^2..];
        }
        return joined;
    }

    public static string ForTable(string name, IReadOnlyCollection<string> used)
    {
        var occupied = new HashSet<string>(used.Select(v => v.ToLowerInvariant()));
        var alias = string.IsNullOrEmpty(BaseAlias(name)) ? "t" : BaseAlias(name);
        var guard = 0;
        while (occupied.Contains(alias.ToLowerInvariant()) && guard++ < 32)
        {
            var extended = Extend(alias, name);
            if (extended == alias) break;
            alias = extended;
        }
        return alias;
    }

    private static string Extend(string alias, string name)
    {
        var consonants = name.Where(IsConsonant).ToList();
        var fromBack = Enumerable.Reverse(consonants);
        foreach (var ch in fromBack.Concat(consonants))
        {
            if (alias.Contains(char.ToLowerInvariant(ch))) continue;
            return alias + ch;
        }
        return alias;
    }

    public static Dictionary<string, string> AliasesIn(string sql)
    {
        var aliases = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var pattern = new Regex(
            @"\b(?:from|join)\s+`?([a-z0-9_]+)`?(?:\s+(?:as\s+)?([a-z0-9_]+))?",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);
        foreach (Match match in pattern.Matches(sql))
        {
            var table = match.Groups[1].Value;
            var alias = match.Groups[2].Value;
            if (alias.Length == 0 || new[] { "on", "where", "join", "group", "order", "limit", "left", "right", "inner" }
                .Any(k => string.Equals(alias, k, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }
            aliases[table] = alias;
        }
        return aliases;
    }
}
