using System.Text.RegularExpressions;

namespace Eling.Core.Database.SqlCompletion;

/// <summary>
/// Builds editor/agent completion suggestions from a SQL prefix and a schema.
/// No transport and no database access here — the caller supplies the schema.
/// </summary>
public static class SqlCompletionService
{
    private static readonly string[] Keywords =
    [
        "SELECT", "FROM", "WHERE", "JOIN", "INNER JOIN", "LEFT JOIN", "ON", "GROUP BY",
        "ORDER BY", "HAVING", "LIMIT", "INSERT", "UPDATE", "DELETE", "SET", "VALUES",
        "AND", "OR", "NOT", "NULL", "IS", "IN", "LIKE", "BETWEEN", "AS", "DISTINCT", "COUNT", "SUM"
    ];

    private static readonly string[] ContextKeywords =
    [
        "FROM", "UPDATE", "INTO", "JOIN", "SELECT", "WHERE", "SET", "ON", "GROUP BY", "ORDER BY", "HAVING"
    ];

    private static readonly Regex LineComment = new(@"--[^\n]*", RegexOptions.Compiled);
    private static readonly Regex BlockComment = new(@"/\*[\s\S]*?\*/", RegexOptions.Compiled);
    private static readonly Regex SingleQuoted = new(@"'(?:''|[^'])*'", RegexOptions.Compiled);
    private static readonly Regex DoubleQuoted = new(@"""(?:""""|[^""])*""", RegexOptions.Compiled);
    private static readonly Regex BacktickQuoted = new(@"`(?:``|[^`])*`", RegexOptions.Compiled);
    private static readonly Regex DotMatch = new(@"(?:^|[^a-z0-9_])([a-z0-9_]+)\.\s*([a-z0-9_]*)$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex ContextMatch = new(
        "(?:" + string.Join("|", ContextKeywords) + @")\s+([a-z0-9_]*)$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex TrailingWord = new(@"([a-z0-9_]+)\s*$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static IReadOnlyList<SqlCompletionItem> Suggest(
        string prefix,
        DatabaseSchemaInfo schema,
        IReadOnlyList<string> lastColumns)
    {
        var stripped = StripLiterals(prefix);
        var tables = schema.Tables;
        var suggestions = new List<SqlCompletionItem>();

        var dot = DotMatch.Match(stripped);
        if (dot.Success)
        {
            var alias = dot.Groups[1].Value.ToLowerInvariant();
            var aliases = SqlAlias.AliasesIn(stripped);
            var table = tables.FirstOrDefault(t =>
            {
                var assigned = aliases.TryGetValue(t.Name, out var value)
                    ? value
                    : SqlAlias.ForTable(t.Name, aliases.Values);
                return string.Equals(assigned, alias, StringComparison.OrdinalIgnoreCase);
            });
            var columns = table?.Columns
                ?? lastColumns.Select(name => new ColumnSchema(name, string.Empty, false, false)).ToList();
            foreach (var column in columns)
            {
                if (!Matches(column.Name, dot.Groups[2].Value)) continue;
                suggestions.Add(new SqlCompletionItem(
                    column.Name, "Field", column.Name,
                    string.IsNullOrEmpty(column.DataType) ? null : column.DataType));
            }
            return suggestions;
        }

        var context = ContextMatch.Match(stripped);
        var trailing = TrailingWord.Match(stripped);
        var word = context.Success ? context.Groups[1].Value : (trailing.Success ? trailing.Groups[1].Value : string.Empty);
        var keyword = string.Empty;
        if (context.Success)
        {
            var piece = context.Value.Trim();
            keyword = ContextKeywords.FirstOrDefault(k => piece.StartsWith(k, StringComparison.OrdinalIgnoreCase)) ?? string.Empty;
        }

        if (string.Equals(keyword, "JOIN", StringComparison.OrdinalIgnoreCase))
        {
            var aliases = SqlAlias.AliasesIn(stripped);
            var used = new HashSet<string>(aliases.Keys, StringComparer.OrdinalIgnoreCase);
            var related = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var table in tables)
            {
                foreach (var fk in table.ForeignKeys)
                {
                    if (used.Contains(fk.ReferencesTable)) related.Add(table.Name);
                    if (used.Contains(table.Name)) related.Add(fk.ReferencesTable);
                }
            }
            foreach (var table in tables)
            {
                if (used.Contains(table.Name) || !Matches(table.Name, word)) continue;
                var usedForAlias = aliases.Values.Concat([aliasHint(aliases, word)]).ToList();
                var alias = SqlAlias.ForTable(table.Name, usedForAlias);
                var fk = table.ForeignKeys.FirstOrDefault(key => used.Contains(key.ReferencesTable));
                var leftAlias = fk is null
                    ? aliases.Values.FirstOrDefault() ?? string.Empty
                    : (aliases.TryGetValue(fk.ReferencesTable, out var value) ? value : SqlAlias.ForTable(fk.ReferencesTable, []));
                var insert = fk is null
                    ? $"JOIN {Quote(table.Name)} {alias} ON "
                    : $"JOIN {Quote(table.Name)} {alias} ON {leftAlias}.{fk.ReferencesColumn} = {alias}.{fk.Column}";
                suggestions.Add(new SqlCompletionItem(
                    table.Name, "Class", insert,
                    related.Contains(table.Name) ? "related by foreign key" : "table",
                    (related.Contains(table.Name) ? "0" : "1") + table.Name));
            }
            return suggestions;
        }

        var wantsTables = new[] { "FROM", "UPDATE", "INTO" }.Any(k => string.Equals(keyword, k, StringComparison.OrdinalIgnoreCase));
        if (wantsTables || (keyword.Length == 0 && word.Length > 0))
        {
            foreach (var table in tables)
            {
                if (Matches(table.Name, word))
                    suggestions.Add(new SqlCompletionItem(table.Name, "Class", Quote(table.Name), "table"));
            }
        }
        if (!wantsTables)
        {
            var columns = tables.SelectMany(t => t.Columns).Select(c => c.Name)
                .Concat(lastColumns)
                .Distinct(StringComparer.OrdinalIgnoreCase);
            foreach (var name in columns)
            {
                if (Matches(name, word))
                    suggestions.Add(new SqlCompletionItem(name, "Field", name));
            }
        }
        foreach (var item in Keywords)
        {
            if (Matches(item, word))
                suggestions.Add(new SqlCompletionItem(item, "Keyword", item));
        }
        return suggestions;
    }

    private static string aliasHint(Dictionary<string, string> aliases, string word)
        => word.Length > 0 && !aliases.ContainsKey(word) ? SqlAlias.ForTable(word, aliases.Values) : string.Empty;

    private static bool Matches(string label, string word)
        => word.Length == 0 || label.StartsWith(word, StringComparison.OrdinalIgnoreCase);

    private static string Quote(string name)
        => name.Contains(' ') ? $"`{name}`" : name;

    private static string StripLiterals(string sql)
    {
        var value = LineComment.Replace(sql, " ");
        value = BlockComment.Replace(value, " ");
        value = SingleQuoted.Replace(value, "''");
        value = DoubleQuoted.Replace(value, "\"\"");
        return BacktickQuoted.Replace(value, "``");
    }
}
