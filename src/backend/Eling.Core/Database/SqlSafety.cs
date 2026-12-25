using Eling.Core.Database.Writes;

namespace Eling.Core.Database;

/// <summary>
/// Decides whether a statement only reads. The text is read the way the database reads it, because
/// quotes and comments differ: what is one string for MySQL can be two statements for SQLite. Functions with side effects
/// (<c>nextval</c>, <c>pg_terminate_backend</c>) are not recognised: this is not a permission check.
/// </summary>
public static class SqlSafety
{
    /// <summary>Marks a MySQL <c>/*! … */</c> comment, whose text runs as SQL.</summary>
    internal const string ExecutableComment = "/*!";

    /// <summary>Marks a MySQL <c>/*+ … */</c> hint with a quote in it.</summary>
    internal const string QuotedHint = "/*+";

    private static readonly HashSet<string> MutationKeywords = new(StringComparer.OrdinalIgnoreCase)
    {
        "insert", "update", "delete", "drop", "alter", "create", "truncate",
        "replace", "grant", "revoke", "attach", "detach", "vacuum"
    };

    /// <summary>These are also functions that only compute a value: <c>replace(name, 'a', 'b')</c>.</summary>
    private static readonly HashSet<string> MutationKeywordsAlsoFunctions = new(StringComparer.OrdinalIgnoreCase)
    {
        "insert", "replace", "truncate"
    };

    private static readonly HashSet<string> ReadOnlyStartKeywords = new(StringComparer.OrdinalIgnoreCase)
    {
        "select", "explain", "pragma", "show", "describe", "desc", "with"
    };

    /// <summary>Pragmas whose argument names what to read. An argument of any other pragma sets a value.</summary>
    private static readonly HashSet<string> PragmasWithReadArgument = new(StringComparer.OrdinalIgnoreCase)
    {
        "table_info", "table_xinfo", "table_list", "index_info", "index_xinfo", "index_list",
        "foreign_key_list", "foreign_key_check", "integrity_check", "quick_check"
    };

    /// <summary>Pragmas that change the database without any argument.</summary>
    private static readonly HashSet<string> PragmasThatAct = new(StringComparer.OrdinalIgnoreCase)
    {
        "incremental_vacuum", "optimize", "wal_checkpoint"
    };

    /// <param name="sql">The text to check.</param>
    /// <param name="provider">
    /// The database that will run it. Without it every reading has to be harmless, which also refuses a
    /// few queries that are fine for one database only, such as a bracketed keyword in SQLite.
    /// </param>
    public static SqlClassification Classify(string? sql, DatabaseProvider? provider = null)
    {
        if (string.IsNullOrWhiteSpace(sql))
        {
            return new SqlClassification(SqlVerdict.Rejected, "empty statement");
        }

        // Drivers and databases disagree on whether the text ends here.
        if (sql.Contains('\0'))
        {
            return new SqlClassification(SqlVerdict.Rejected, "statement contains a null character");
        }

        var readings = SqlDialectReading.For(provider)
            .Select(dialect => dialect.ReadStatements(sql))
            .Where(statements => statements.Count > 0)
            .Select(Classify)
            .ToList();
        return readings.Find(c => c.Verdict == SqlVerdict.Mutation)
            ?? readings.Find(c => c.Verdict != SqlVerdict.ReadOnly)
            ?? readings.FirstOrDefault()
            ?? new SqlClassification(SqlVerdict.Rejected, "statement is empty or has an unclosed quote");
    }

    private static SqlClassification Classify(IReadOnlyList<IReadOnlyList<SqlToken>> statements)
    {
        // "(SELECT 1) UNION (SELECT 2)" is a query, so brackets do not hide the first word.
        var body = statements[0].SkipWhile(t => IsPunctuation(t, "(")).ToList();
        var first = body.Count > 0 && body[0].Kind == SqlTokenKind.Word ? body[0].Text : string.Empty;

        // Mutation statements: classified as Mutation (not executed by /query).
        if (MutationKeywords.Contains(first))
        {
            return new SqlClassification(SqlVerdict.Mutation, null, first.ToUpperInvariant());
        }

        if (!ReadOnlyStartKeywords.Contains(first))
        {
            return new SqlClassification(SqlVerdict.Rejected, "statement is not a recognized read or mutation command");
        }

        // The adapters run CommandText, which allows stacked statements.
        if (statements.Count > 1)
        {
            return new SqlClassification(SqlVerdict.Rejected, "only a single statement is allowed");
        }

        var problem = FindWrite(body) ?? FindPragmaWrite(body);
        return problem is null
            ? new SqlClassification(SqlVerdict.ReadOnly, null)
            : new SqlClassification(SqlVerdict.Rejected, problem);
    }

    private static string? FindWrite(List<SqlToken> body)
    {
        for (var i = 0; i < body.Count; i++)
        {
            if (IsPunctuation(body[i], ExecutableComment))
            {
                return "executable comments are not allowed";
            }

            if (IsPunctuation(body[i], QuotedHint))
            {
                return "optimizer hints with quotes are not allowed";
            }

            // "t.update" is a column.
            if (body[i].Kind != SqlTokenKind.Word || (i > 0 && IsPunctuation(body[i - 1], ".")))
            {
                continue;
            }

            var word = body[i].Text.ToLowerInvariant();

            // SELECT … INTO writes a file (OUTFILE, DUMPFILE) or creates a table.
            if (word == "into")
            {
                return "SELECT ... INTO writes its result";
            }

            var isShowCreate = i == 1 && word == "create" && IsWord(body[0], "show");
            var isFunction = MutationKeywordsAlsoFunctions.Contains(word) && i + 1 < body.Count && IsPunctuation(body[i + 1], "(");
            if (MutationKeywords.Contains(word) && !isShowCreate && !isFunction)
            {
                return $"statement contains mutation keyword '{word}'";
            }
        }

        return null;
    }

    private static string? FindPragmaWrite(List<SqlToken> body)
    {
        // EXPLAIN does not stop SQLite from applying a pragma.
        var start = 0;
        if (IsWord(body[0], "explain"))
        {
            start = body.Count > 1 && IsWord(body[1], "query") ? 3 : 1;
        }

        if (start >= body.Count || !IsWord(body[start], "pragma"))
        {
            return null;
        }

        var nameIndex = start + 1;
        if (nameIndex + 2 < body.Count && IsPunctuation(body[nameIndex + 1], "."))
        {
            nameIndex += 2;
        }

        if (nameIndex >= body.Count)
        {
            return "PRAGMA needs a name";
        }

        var name = body[nameIndex].Text.Trim('"', '`', '\'', '[', ']');
        var hasArgument = nameIndex + 1 < body.Count;
        return PragmasThatAct.Contains(name) || (hasArgument && !PragmasWithReadArgument.Contains(name))
            ? $"PRAGMA {name} changes the database when used like this"
            : null;
    }

    private static bool IsPunctuation(SqlToken token, string text) =>
        token.Kind == SqlTokenKind.Punctuation && token.Text == text;

    private static bool IsWord(SqlToken token, string word) =>
        token.Kind == SqlTokenKind.Word && string.Equals(token.Text, word, StringComparison.OrdinalIgnoreCase);
}
