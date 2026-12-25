using Eling.Core.Database.Writes;

namespace Eling.Core.Database;

/// <summary>
/// How one database reads quotes and comments. The same text can be one harmless query for SQLite
/// and two statements for MySQL.
/// </summary>
internal sealed class SqlDialectReading
{
    private static readonly IReadOnlyList<SqlDialectReading> All =
    [
        new(DatabaseProvider.Sqlite),
        new(DatabaseProvider.MySql),
        new(DatabaseProvider.PostgreSql)
    ];

    private readonly DatabaseProvider _databaseProvider;

    private SqlDialectReading(DatabaseProvider provider) => _databaseProvider = provider;

    /// <summary>The reading of one database, or all of them when it is not known.</summary>
    public static IReadOnlyList<SqlDialectReading> For(DatabaseProvider? provider) =>
        All.FirstOrDefault(reading => reading._databaseProvider == provider) is { } known ? [known] : All;

    private bool IsMySql => _databaseProvider == DatabaseProvider.MySql;

    private bool IsPostgres => _databaseProvider == DatabaseProvider.PostgreSql;

    /// <summary>
    /// The statements without comments. A last statement whose quote never closes is left
    /// out: this database cannot run it, but it would run the ones before it.
    /// </summary>
    public IReadOnlyList<IReadOnlyList<SqlToken>> ReadStatements(string sql)
    {
        var statements = new List<IReadOnlyList<SqlToken>>();
        var current = new List<SqlToken>();
        var escapeStringEnd = -1;
        var i = 0;
        while (i < sql.Length)
        {
            var c = sql[i];
            if (IsSpace(c))
            {
                i++;
                continue;
            }

            if (StartsLineComment(sql, i))
            {
                i = EndOfLine(sql, i);
                continue;
            }

            var start = i;
            if (c == '/' && Next(sql, i) == '*')
            {
                // MySQL and MariaDB run the text inside these.
                if (IsMySql && (Next(sql, i + 1) == '!' || (Next(sql, i + 1) == 'M' && Next(sql, i + 2) == '!')))
                {
                    current.Add(new SqlToken(SqlTokenKind.Punctuation, SqlSafety.ExecutableComment, i));
                }

                i = EndOfBlockComment(sql, i);

                // A quoted name in a MySQL hint can contain the end mark, so the end is not certain.
                if (IsMySql && Next(sql, start + 1) == '+' && sql.AsSpan(start, i - start).IndexOfAny('\'', '"', '`') >= 0)
                {
                    current.Add(new SqlToken(SqlTokenKind.Punctuation, SqlSafety.QuotedHint, start));
                }

                continue;
            }

            if (c == ';')
            {
                if (current.Count > 0) statements.Add(current);
                current = [];
                i++;
                continue;
            }

            if (c is '\'' or '"' or '`' || (c == '[' && _databaseProvider == DatabaseProvider.Sqlite))
            {
                var hasEscapes = HasBackslashEscapes(c, current, sql, i, escapeStringEnd);
                i = EndOfQuote(sql, i, hasEscapes);
                if (i < 0) return statements;
                if (hasEscapes) escapeStringEnd = i;
                current.Add(new SqlToken(c == '\'' ? SqlTokenKind.String : SqlTokenKind.QuotedIdentifier, sql[start..i], start));
                continue;
            }

            if (c == '$' && IsPostgres && DollarTag(sql, i) is { } tag)
            {
                var close = sql.IndexOf(tag, i + tag.Length, StringComparison.Ordinal);
                if (close < 0) return statements;
                i = close + tag.Length;
                current.Add(new SqlToken(SqlTokenKind.String, sql[start..i], start));
                continue;
            }

            // MySQL 5.7 and MariaDB read "\N" as NULL, also when a word follows at once.
            if (c == '\\' && IsMySql && Next(sql, i) == 'N')
            {
                i += 2;
                current.Add(new SqlToken(SqlTokenKind.Number, sql[start..i], start));
                continue;
            }

            if (char.IsAsciiDigit(c))
            {
                i = EndOfNumber(sql, i);
                current.Add(new SqlToken(SqlTokenKind.Number, sql[start..i], start));
                continue;
            }

            if (StartsName(c))
            {
                while (i < sql.Length && (ContinuesName(sql[i]) || sql[i] == '$')) i++;
                current.Add(new SqlToken(SqlTokenKind.Word, sql[start..i], start));
                continue;
            }

            current.Add(new SqlToken(SqlTokenKind.Punctuation, c.ToString(), start));
            i++;
        }

        if (current.Count > 0) statements.Add(current);
        return statements;
    }

    private static char Next(string sql, int i) => i + 1 < sql.Length ? sql[i + 1] : '\0';

    /// <summary>
    /// ASCII only: to all three databases a no-break space is part of a name. The exception is the byte
    /// order mark, which SQLite skips between words.
    /// </summary>
    private bool IsSpace(char c) =>
        c is ' ' or (>= '\t' and <= '\r') || (c == '\uFEFF' && _databaseProvider == DatabaseProvider.Sqlite);

    /// <summary>All three databases accept every character from U+0080 up in a name, not only letters.</summary>
    private static bool StartsName(char c) => char.IsAsciiLetter(c) || c == '_' || c >= '\u0080';

    private static bool ContinuesName(char c) => StartsName(c) || char.IsAsciiDigit(c);

    /// <summary>The exponent belongs to the number: MySQL reads "1e5INTO" as a number and a keyword.</summary>
    private static int EndOfNumber(string sql, int i)
    {
        while (i < sql.Length && (char.IsAsciiDigit(sql[i]) || sql[i] == '.')) i++;
        if (i < sql.Length && sql[i] is 'e' or 'E')
        {
            var digits = Next(sql, i) is '+' or '-' ? i + 2 : i + 1;
            if (digits < sql.Length && char.IsAsciiDigit(sql[digits]))
            {
                i = digits;
                while (i < sql.Length && char.IsAsciiDigit(sql[i])) i++;
            }
        }

        return i;
    }

    private bool StartsLineComment(string sql, int i)
    {
        if (sql[i] == '#') return IsMySql;
        if (sql[i] != '-' || Next(sql, i) != '-') return false;

        // For MySQL "1--1" is a subtraction. ASCII only, like its lexer: a no-break space does not count.
        return !IsMySql || i + 2 >= sql.Length || sql[i + 2] is <= ' ' or '\x7f';
    }

    private int EndOfLine(string sql, int i)
    {
        while (i < sql.Length && sql[i] != '\n' && !(IsPostgres && sql[i] == '\r')) i++;
        return i;
    }

    /// <summary>An unclosed comment reaches to the end, because SQLite runs the statement before it.</summary>
    private int EndOfBlockComment(string sql, int i)
    {
        var depth = 1;
        i += 2;
        while (i < sql.Length)
        {
            if (sql[i] == '*' && Next(sql, i) == '/')
            {
                i += 2;
                if (--depth == 0) return i;
            }
            else if (IsPostgres && sql[i] == '/' && Next(sql, i) == '*')
            {
                depth++;
                i += 2;
            }
            else
            {
                i++;
            }
        }

        return sql.Length;
    }

    private bool HasBackslashEscapes(char quote, List<SqlToken> before, string sql, int position, int escapeStringEnd)
    {
        if (IsMySql) return quote is '\'' or '"';
        if (!IsPostgres || quote != '\'' || before.Count == 0) return false;

        // PostgreSQL joins strings with a line break between them, and the rules of the first one stay.
        var previous = before[^1];
        if (previous.Kind == SqlTokenKind.String)
        {
            return previous.End == escapeStringEnd
                && sql.AsSpan(previous.End, position - previous.End).IndexOfAny('\n', '\r') >= 0;
        }

        return previous.Kind == SqlTokenKind.Word
            && string.Equals(previous.Text, "e", StringComparison.OrdinalIgnoreCase)
            && previous.End == position;
    }

    private static int EndOfQuote(string sql, int i, bool backslashEscapes)
    {
        var isBracket = sql[i] == '[';
        var close = isBracket ? ']' : sql[i];
        i++;
        while (i < sql.Length)
        {
            if (backslashEscapes && sql[i] == '\\')
            {
                i += 2;
            }
            else if (sql[i] != close)
            {
                i++;
            }
            else if (!isBracket && Next(sql, i) == close)
            {
                i += 2;
            }
            else
            {
                return i + 1;
            }
        }

        return -1;
    }

    private static string? DollarTag(string sql, int i)
    {
        var end = i + 1;
        while (end < sql.Length && ContinuesName(sql[end])) end++;
        return end < sql.Length && sql[end] == '$' && !char.IsAsciiDigit(sql[i + 1]) ? sql[i..(end + 1)] : null;
    }
}
