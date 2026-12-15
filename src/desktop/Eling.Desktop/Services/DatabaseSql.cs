using System;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Eling.Desktop.Services;

/// <summary>
/// The SQL-side helpers the Databases page shares: deciding whether a statement
/// is a write, printing one result cell, and quoting an identifier. Pure
/// functions, so they are unit-tested without a backend.
/// </summary>
public static class DatabaseSql
{
    private static readonly string[] MutationVerbs =
        ["insert", "update", "delete", "create", "alter", "drop", "truncate", "replace", "merge"];

    /// <summary>
    /// Whether the statement is a write, so it goes through the mutate endpoint
    /// instead of the read-only query one. Mirrors the dashboard's classifier:
    /// the first keyword decides, after leading whitespace and comments. The
    /// backend re-classifies anyway and refuses a write sent as a read.
    /// </summary>
    public static bool IsMutation(string? sql)
    {
        var keyword = FirstKeyword(sql);
        return keyword is not null
            && Array.Exists(MutationVerbs, verb => string.Equals(verb, keyword, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>The first SQL keyword, skipping whitespace and leading comments.</summary>
    public static string? FirstKeyword(string? sql)
    {
        if (string.IsNullOrWhiteSpace(sql)) return null;

        var text = sql.AsSpan();
        var i = 0;
        while (i < text.Length)
        {
            var c = text[i];
            if (char.IsWhiteSpace(c))
            {
                i++;
                continue;
            }

            // -- line comment (also #, the MySQL form)
            if (c == '-' && i + 1 < text.Length && text[i + 1] == '-')
            {
                i = SkipLine(text, i);
                continue;
            }

            if (c == '#')
            {
                i = SkipLine(text, i);
                continue;
            }

            // /* block comment */
            if (c == '/' && i + 1 < text.Length && text[i + 1] == '*')
            {
                var end = text[(i + 2)..].IndexOf("*/".AsSpan());
                i = end < 0 ? text.Length : i + 2 + end + 2;
                continue;
            }

            var start = i;
            while (i < text.Length && (char.IsLetterOrDigit(text[i]) || text[i] == '_'))
            {
                i++;
            }

            return i == start ? null : text[start..i].ToString();
        }

        return null;
    }

    private static int SkipLine(ReadOnlySpan<char> text, int from)
    {
        var newline = text[from..].IndexOf('\n');
        return newline < 0 ? text.Length : from + newline + 1;
    }

    /// <summary>
    /// One result cell as display text. The backend serializes heterogeneous
    /// values, so a deserialized row holds <see cref="JsonElement"/> values next
    /// to plain CLR ones; both print the same way. NULL stays visible as
    /// <c>NULL</c> instead of an empty cell, and line breaks collapse so one row
    /// stays one row.
    /// </summary>
    public static string Format(object? value)
    {
        var text = value switch
        {
            null or DBNull => "NULL",
            JsonElement element => FormatElement(element),
            string s => s,
            bool b => b ? "true" : "false",
            byte[] bytes => $"{bytes.Length} bytes",
            DateTime dt => dt.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
            DateTimeOffset dto => dto.ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture),
            IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
            _ => value.ToString() ?? "NULL",
        };

        return text.Replace("\r\n", " ").Replace("\r", " ").Replace("\n", " ");
    }

    private static string FormatElement(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.Null or JsonValueKind.Undefined => "NULL",
        JsonValueKind.String => element.GetString() ?? "NULL",
        JsonValueKind.True => "true",
        JsonValueKind.False => "false",
        JsonValueKind.Number => element.GetRawText(),
        _ => element.GetRawText(),
    };

    /// <summary>The identifier quote for a provider: MySQL uses backticks, the rest double quotes.</summary>
    public static string QuoteIdentifier(string? provider, string name)
    {
        var quote = string.Equals(provider, "MySql", StringComparison.OrdinalIgnoreCase) ? '`' : '"';
        var doubled = name.Replace(quote.ToString(), new string(quote, 2), StringComparison.Ordinal);
        return $"{quote}{doubled}{quote}";
    }

    /// <summary>A starter SELECT for a table, opened into the SQL editor.</summary>
    public static string SelectFrom(string? provider, string table, int? limit = null)
    {
        var builder = new StringBuilder("SELECT * FROM ").Append(QuoteIdentifier(provider, table));
        if (limit is > 0)
        {
            builder.Append(" LIMIT ").Append(limit.Value.ToString(CultureInfo.InvariantCulture));
        }

        builder.Append(';');
        return builder.ToString();
    }
}
