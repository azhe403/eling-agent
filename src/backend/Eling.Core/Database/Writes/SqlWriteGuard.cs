namespace Eling.Core.Database.Writes;

/// <summary>
/// The strict check in front of the write tools: exactly one statement, in the
/// tool's own form, with nothing that could write, change schema, or hide a
/// second statement. It fails closed - a construct the tokenizer cannot read
/// unambiguously under every supported provider's quoting rules is refused.
///
/// <para>
/// It does not reuse <see cref="SqlSafety"/>: that classifier only looks at the
/// first keyword, which is enough to keep the read route read-only but not
/// enough to bound a write.
/// </para>
/// </summary>
public static class SqlWriteGuard
{
    /// <summary>
    /// Keywords that may never appear outside string literals and quoted
    /// identifiers. The tool's own leading verb is exempted by position.
    /// </summary>
    private static readonly HashSet<string> Forbidden = new(StringComparer.OrdinalIgnoreCase)
    {
        "insert", "update", "delete", "merge", "truncate", "drop", "alter", "create",
        "grant", "revoke", "attach", "detach", "vacuum", "with", "returning"
    };

    /// <summary>Table-introducing words that would make a second target.</summary>
    private static readonly HashSet<string> JoinWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "join", "from", "using", "straight_join"
    };

    public static SqlWritePlan Check(SqlWriteVerb verb, string? sql)
    {
        if (string.IsNullOrWhiteSpace(sql))
        {
            throw new SqlWriteGuardException("sql is required");
        }

        var tokens = Tokenize(sql);
        if (tokens.Count == 0)
        {
            throw new SqlWriteGuardException("sql is required");
        }

        // One trailing semicolon is tolerated; anything after a semicolon is a
        // second statement.
        var end = tokens.Count;
        if (tokens[^1].Kind == SqlTokenKind.Punctuation && tokens[^1].Text == ";")
        {
            end--;
        }
        else if (tokens.Any(t => t.Kind == SqlTokenKind.Punctuation && t.Text == ";"))
        {
            throw new SqlWriteGuardException("only a single statement is allowed");
        }
        if (tokens.Take(end).Any(t => t.Kind == SqlTokenKind.Punctuation && t.Text == ";"))
        {
            throw new SqlWriteGuardException("only a single statement is allowed");
        }

        var body = end == tokens.Count ? tokens : tokens.Take(end).ToList();
        if (body.Count == 0)
        {
            throw new SqlWriteGuardException("sql is required");
        }

        var verbWord = verb switch
        {
            SqlWriteVerb.Insert => "insert",
            SqlWriteVerb.Update => "update",
            _ => "delete"
        };
        if (!IsWord(body[0], verbWord))
        {
            throw new SqlWriteGuardException($"this tool only runs {verbWord.ToUpperInvariant()} statements");
        }

        // The tool's own form, with no modifiers between the words:
        // INSERT INTO t, UPDATE t, DELETE FROM t.
        var tableIndex = verb switch
        {
            SqlWriteVerb.Insert => Expect(body, 1, "into") + 1,
            SqlWriteVerb.Update => 1,
            _ => Expect(body, 1, "from") + 1
        };
        if (tableIndex >= body.Count || body[tableIndex].Kind is not (SqlTokenKind.Word or SqlTokenKind.QuotedIdentifier))
        {
            throw new SqlWriteGuardException("the statement must name its target table right after the verb");
        }
        var table = body[tableIndex].Name;

        // Every keyword scan below skips string literals and quoted identifiers,
        // and tracks parenthesis depth so subqueries are read as part of the
        // statement rather than as its top level.
        var depth = 0;
        var hasWhere = false;
        var insertSource = false;
        for (var i = 0; i < body.Count; i++)
        {
            var token = body[i];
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

            // The leading verb is the one place the verb word is allowed.
            if (i > 0 && Forbidden.Contains(word))
            {
                throw new SqlWriteGuardException($"statement contains forbidden keyword '{word.ToLowerInvariant()}'");
            }

            // REPLACE is only the function, never the statement.
            if (string.Equals(word, "replace", StringComparison.OrdinalIgnoreCase)
                && (i + 1 >= body.Count || body[i + 1].Kind != SqlTokenKind.Punctuation || body[i + 1].Text != "("))
            {
                throw new SqlWriteGuardException("statement contains forbidden keyword 'replace'");
            }

            if (depth == 0 && string.Equals(word, "where", StringComparison.OrdinalIgnoreCase))
            {
                hasWhere = true;
            }

            // A second target table on the top level: UPDATE a JOIN b,
            // UPDATE ... FROM, DELETE ... USING, DELETE a FROM a JOIN b.
            // INSERT is exempt: its FROM belongs to the read source.
            if (depth == 0 && i > tableIndex && verb != SqlWriteVerb.Insert && JoinWords.Contains(word))
            {
                throw new SqlWriteGuardException("only one target table is allowed");
            }

            if (verb == SqlWriteVerb.Insert && i > tableIndex)
            {
                if (string.Equals(word, "values", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(word, "select", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(word, "set", StringComparison.OrdinalIgnoreCase))
                {
                    insertSource = true;
                }
                if (string.Equals(word, "duplicate", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(word, "conflict", StringComparison.OrdinalIgnoreCase))
                {
                    throw new SqlWriteGuardException("upsert and conflict clauses are not allowed");
                }
            }
        }

        if (depth != 0) throw new SqlWriteGuardException("unbalanced parentheses");

        // A comma right after the target table is the multi-table UPDATE form.
        if (verb == SqlWriteVerb.Update && tableIndex + 1 < body.Count
            && body[tableIndex + 1].Kind == SqlTokenKind.Punctuation && body[tableIndex + 1].Text == ",")
        {
            throw new SqlWriteGuardException("only one target table is allowed");
        }

        if (verb is SqlWriteVerb.Update or SqlWriteVerb.Delete && !hasWhere)
        {
            throw new SqlWriteGuardException($"{verb.ToString().ToUpperInvariant()} must carry a WHERE clause");
        }

        if (verb == SqlWriteVerb.Insert && !insertSource)
        {
            throw new SqlWriteGuardException("INSERT must carry VALUES, SET or SELECT");
        }

        return new SqlWritePlan(verb, table, body, sql);
    }

    private static int Expect(IReadOnlyList<SqlToken> tokens, int index, string word)
    {
        if (index >= tokens.Count || !IsWord(tokens[index], word))
        {
            throw new SqlWriteGuardException($"the statement must read {word.ToUpperInvariant()} right after the verb");
        }
        return index;
    }

    private static bool IsWord(SqlToken token, string word) =>
        token.Kind == SqlTokenKind.Word && string.Equals(token.Text, word, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Splits a statement into tokens, refusing anything whose reading differs
    /// between the supported providers: no comments, no backslash escapes, no
    /// dollar-quoted strings, no bracket identifiers, no unterminated quotes.
    /// </summary>
    public static IReadOnlyList<SqlToken> Tokenize(string sql)
    {
        var tokens = new List<SqlToken>();
        var i = 0;
        var n = sql.Length;
        while (i < n)
        {
            var c = sql[i];
            if (char.IsWhiteSpace(c))
            {
                i++;
                continue;
            }

            // No comments of any kind: MySQL runs the body of /*! */.
            if ((c == '-' && i + 1 < n && sql[i + 1] == '-') || (c == '/' && i + 1 < n && sql[i + 1] == '*') || c == '#')
            {
                throw new SqlWriteGuardException("SQL comments are not allowed");
            }

            if (c == '\'')
            {
                var start = i;
                i++;
                var closed = false;
                while (i < n)
                {
                    if (sql[i] == '\\')
                    {
                        // MySQL reads a backslash escape, the others do not:
                        // the same text means different strings.
                        throw new SqlWriteGuardException("backslash escapes in string literals are not allowed");
                    }
                    if (sql[i] == '\'')
                    {
                        if (i + 1 < n && sql[i + 1] == '\'')
                        {
                            i += 2;
                            continue;
                        }
                        i++;
                        closed = true;
                        break;
                    }
                    i++;
                }
                if (!closed) throw new SqlWriteGuardException("unterminated string literal");
                tokens.Add(new SqlToken(SqlTokenKind.String, sql[start..i], start));
                continue;
            }

            if (c == '"' || c == '`')
            {
                var quote = c;
                var start = i;
                i++;
                var closed = false;
                while (i < n)
                {
                    if (sql[i] == quote)
                    {
                        if (i + 1 < n && sql[i + 1] == quote)
                        {
                            i += 2;
                            continue;
                        }
                        i++;
                        closed = true;
                        break;
                    }
                    i++;
                }
                if (!closed) throw new SqlWriteGuardException("unterminated quoted identifier");
                tokens.Add(new SqlToken(SqlTokenKind.QuotedIdentifier, sql[start..i], start));
                continue;
            }

            if (c == '[')
            {
                // Bracket identifiers are SQL Server only: no provider here
                // reads them, so the statement is ambiguous.
                throw new SqlWriteGuardException("bracket identifiers are not supported");
            }

            if (c == '$')
            {
                // $1 is a placeholder; $tag$ starts a dollar-quoted string,
                // which only PostgreSQL understands.
                var j = i + 1;
                while (j < n && (char.IsLetterOrDigit(sql[j]) || sql[j] == '_')) j++;
                if (j < n && sql[j] == '$')
                {
                    throw new SqlWriteGuardException("dollar-quoted strings are not supported");
                }
                tokens.Add(new SqlToken(SqlTokenKind.Punctuation, sql[i..j], i));
                i = j;
                continue;
            }

            if (char.IsDigit(c))
            {
                var start = i;
                while (i < n && (char.IsDigit(sql[i]) || sql[i] == '.')) i++;
                tokens.Add(new SqlToken(SqlTokenKind.Number, sql[start..i], start));
                continue;
            }

            if (char.IsLetter(c) || c == '_')
            {
                var start = i;
                while (i < n && (char.IsLetterOrDigit(sql[i]) || sql[i] == '_' || sql[i] == '$')) i++;
                tokens.Add(new SqlToken(SqlTokenKind.Word, sql[start..i], start));
                continue;
            }

            tokens.Add(new SqlToken(SqlTokenKind.Punctuation, c.ToString(), i));
            i++;
        }

        return tokens;
    }
}
