namespace Eling.Core.Database.Writes;

/// <summary>
/// The strict check in front of the DDL tool: exactly one statement, one of
/// CREATE / ALTER / DROP, on a TABLE, INDEX or VIEW, with nothing that could
/// write data or hide a second statement. It reads through
/// <see cref="SqlWriteGuard.Tokenize"/>, so comments, ambiguous quoting and
/// unbalanced text are refused by the same rules as the write tools.
///
/// <para>
/// Triggers, functions, procedures, users, grants and database-level objects
/// are refused: a body can carry arbitrary statements, and the rest is not
/// table management.
/// </para>
/// </summary>
public static class SqlDdlGuard
{
    private static readonly HashSet<string> ObjectKinds = new(StringComparer.OrdinalIgnoreCase)
    {
        "table", "index", "view"
    };

    /// <summary>
    /// Words that may never appear outside string literals and quoted
    /// identifiers. UPDATE is allowed only as part of ON UPDATE (a column
    /// option or a foreign-key action), never as a statement of its own.
    /// </summary>
    private static readonly HashSet<string> Forbidden = new(StringComparer.OrdinalIgnoreCase)
    {
        "insert", "merge", "truncate", "grant", "revoke", "attach", "detach",
        "vacuum", "with", "returning", "exec", "execute", "call", "copy", "pragma",
        "load", "outfile", "dumpfile"
    };

    public static SqlDdlPlan Check(string? sql)
    {
        if (string.IsNullOrWhiteSpace(sql))
        {
            throw new SqlWriteGuardException("sql is required");
        }

        var tokens = SqlWriteGuard.SingleStatement(SqlWriteGuard.Tokenize(sql));

        if (tokens[0].Kind != SqlTokenKind.Word)
        {
            throw new SqlWriteGuardException("the statement must start with CREATE, ALTER or DROP");
        }
        var verb = tokens[0].Text.ToLowerInvariant();
        if (verb is not ("create" or "alter" or "drop"))
        {
            throw new SqlWriteGuardException("only CREATE, ALTER and DROP are allowed");
        }

        var i = 1;
        // CREATE OR REPLACE and CREATE UNIQUE INDEX are the two extra forms.
        var replaces = verb == "create" && IsWord(tokens, i, "or") && IsWord(tokens, i + 1, "replace");
        if (replaces)
        {
            i += 2;
        }
        if (verb == "create" && IsWord(tokens, i, "unique"))
        {
            i++;
        }
        if (i >= tokens.Count || tokens[i].Kind != SqlTokenKind.Word || !ObjectKinds.Contains(tokens[i].Text))
        {
            throw new SqlWriteGuardException($"only TABLE, INDEX and VIEW are allowed after {verb.ToUpperInvariant()}");
        }
        var kind = tokens[i].Text.ToLowerInvariant();
        i++;

        // IF [NOT] EXISTS sits between the kind and the name.
        if (IsWord(tokens, i, "if"))
        {
            i++;
            if (IsWord(tokens, i, "not")) i++;
            if (!IsWord(tokens, i, "exists"))
            {
                throw new SqlWriteGuardException("unreadable IF clause");
            }
            i++;
        }

        if (i >= tokens.Count || tokens[i].Kind is not (SqlTokenKind.Word or SqlTokenKind.QuotedIdentifier))
        {
            throw new SqlWriteGuardException($"the statement must name its {kind}");
        }
        var name = tokens[i].Name;
        i++;
        if (i + 1 < tokens.Count && IsPunct(tokens[i], ".") &&
            tokens[i + 1].Kind is SqlTokenKind.Word or SqlTokenKind.QuotedIdentifier)
        {
            name = name + "." + tokens[i + 1].Name;
            i += 2;
        }

        // MariaDB drops the existing table or index and creates the new one. A
        // replaced view loses no data.
        var destructive = replaces && kind != "view";
        var depth = 0;
        for (var j = 0; j < tokens.Count; j++)
        {
            var token = tokens[j];
            if (token.Kind == SqlTokenKind.Punctuation)
            {
                if (token.Text == "(") depth++;
                else if (token.Text == ")")
                {
                    depth--;
                    if (depth < 0) throw new SqlWriteGuardException("unbalanced parentheses");
                }
                continue;
            }
            if (token.Kind != SqlTokenKind.Word) continue;

            var word = token.Text;
            // Any DROP in a DDL statement can destroy data: the table, a
            // column, an index, a view.
            if (string.Equals(word, "drop", StringComparison.OrdinalIgnoreCase))
            {
                destructive = true;
            }
            // UPDATE and DELETE are legal only as ON UPDATE / ON DELETE (a
            // column option or a foreign-key action).
            if (string.Equals(word, "update", StringComparison.OrdinalIgnoreCase)
                || string.Equals(word, "delete", StringComparison.OrdinalIgnoreCase))
            {
                var afterOn = j > 0 && tokens[j - 1].Kind == SqlTokenKind.Word
                    && string.Equals(tokens[j - 1].Text, "on", StringComparison.OrdinalIgnoreCase);
                if (!afterOn)
                {
                    throw new SqlWriteGuardException($"statement contains forbidden keyword '{word.ToLowerInvariant()}'");
                }
                continue;
            }
            if (j > 0 && Forbidden.Contains(word))
            {
                throw new SqlWriteGuardException($"statement contains forbidden keyword '{word.ToLowerInvariant()}'");
            }
        }
        if (depth != 0) throw new SqlWriteGuardException("unbalanced parentheses");

        // An index statement names the table it sits on after ON; that table
        // is the target a person recognises, not the index's own name.
        var target = name;
        if (kind == "index")
        {
            for (var j = i; j < tokens.Count - 1; j++)
            {
                if (IsWord(tokens, j, "on")
                    && tokens[j + 1].Kind is SqlTokenKind.Word or SqlTokenKind.QuotedIdentifier)
                {
                    target = tokens[j + 1].Name;
                    break;
                }
            }
        }

        return new SqlDdlPlan(target, kind, destructive, sql, verb);
    }

    private static bool IsWord(IReadOnlyList<SqlToken> tokens, int index, string word) =>
        index < tokens.Count && tokens[index].Kind == SqlTokenKind.Word
        && string.Equals(tokens[index].Text, word, StringComparison.OrdinalIgnoreCase);

    private static bool IsPunct(SqlToken token, string text) =>
        token.Kind == SqlTokenKind.Punctuation && token.Text == text;
}
