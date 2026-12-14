using System.Globalization;

namespace Eling.Core.Database.Writes;

/// <summary>
/// The provenance columns a write must assign, and the values Eling writes.
///
/// <para>
/// The agent states which provenance columns it is touching; Eling decides
/// the values - the server clock for *_at, the configured identity for *_by.
/// A literal the agent wrote for those columns is replaced, so the approval
/// card can show the statement exactly as it will run.
/// </para>
/// </summary>
public static class ProvenanceStamp
{
    public const string CreatedAt = "created_at";
    public const string CreatedBy = "created_by";
    public const string UpdatedAt = "updated_at";
    public const string UpdatedBy = "updated_by";

    /// <summary>The provenance columns the target table has, read case-insensitively.</summary>
    public sealed record Columns(
        ColumnSchema? CreatedAt,
        ColumnSchema? CreatedBy,
        ColumnSchema? UpdatedAt,
        ColumnSchema? UpdatedBy)
    {
        public bool Any => CreatedAt is not null || CreatedBy is not null || UpdatedAt is not null || UpdatedBy is not null;
    }

    /// <summary>The statement as it will run, plus the provenance columns the table does not have.</summary>
    public sealed record Stamped(
        string Sql,
        IReadOnlyList<string> Absent);

    public static Columns Read(TableSchema table)
    {
        ColumnSchema? Find(string name) =>
            table.Columns.FirstOrDefault(c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase));
        return new Columns(Find(CreatedAt), Find(CreatedBy), Find(UpdatedAt), Find(UpdatedBy));
    }

    /// <summary>
    /// Checks the agent's statement assigns what it must, and returns it with
    /// the provenance values written in.
    /// </summary>
    /// <exception cref="SqlWriteGuardException">
    /// A required column is missing, a column is assigned that this verb may
    /// not touch, a column type cannot hold the value, or the shape cannot be
    /// stamped safely.
    /// </exception>
    public static Stamped Apply(
        SqlWritePlan plan,
        TableSchema table,
        string identity,
        DateTimeOffset now,
        DatabaseProvider provider)
    {
        var columns = Read(table);
        var absent = new List<string>();
        Check(columns.CreatedAt, CreatedAt, absent);
        Check(columns.CreatedBy, CreatedBy, absent);
        Check(columns.UpdatedAt, UpdatedAt, absent);
        Check(columns.UpdatedBy, UpdatedBy, absent);

        if (plan.Verb == SqlWriteVerb.Delete)
        {
            // The row goes away, so nothing is stamped; a delete that assigns
            // provenance columns is still just a delete.
            return new Stamped(plan.Sql, absent);
        }

        var timeLiteral = TimeLiteral(now);
        var identityLiteral = IdentityLiteral(identity);

        var assigned = plan.Verb == SqlWriteVerb.Insert ? AssignedInsert(plan) : AssignedUpdate(plan);
        var required = plan.Verb == SqlWriteVerb.Insert
            ? new[] { (columns.CreatedAt, timeLiteral), (columns.CreatedBy, identityLiteral), (columns.UpdatedAt, timeLiteral), (columns.UpdatedBy, identityLiteral) }
            : new[] { (columns.UpdatedAt, timeLiteral), (columns.UpdatedBy, identityLiteral) };

        var missing = required
            .Where(r => r.Item1 is not null && !assigned.Contains(r.Item1.Name))
            .Select(r => r.Item1!.Name)
            .ToList();
        if (missing.Count > 0)
        {
            throw new SqlWriteGuardException(
                $"the statement must assign these columns (Eling writes their values): {string.Join(", ", missing)}");
        }

        if (plan.Verb == SqlWriteVerb.Update)
        {
            foreach (var forbidden in new[] { columns.CreatedAt, columns.CreatedBy })
            {
                if (forbidden is not null && assigned.Contains(forbidden.Name))
                {
                    throw new SqlWriteGuardException(
                        $"UPDATE must not assign '{forbidden.Name}': creation facts are not the update's to rewrite");
                }
            }
        }

        CheckType(columns.CreatedAt, time: true, provider);
        CheckType(columns.UpdatedAt, time: true, provider);
        CheckType(columns.CreatedBy, time: false, provider);
        CheckType(columns.UpdatedBy, time: false, provider);

        var rewrites = plan.Verb == SqlWriteVerb.Insert
            ? ValuesRewrites(plan, columns, timeLiteral, identityLiteral)
            : SetRewrites(plan, columns, timeLiteral, identityLiteral);

        return new Stamped(Rewrite(plan.Sql, rewrites), absent);
    }

    private static void Check(ColumnSchema? column, string name, List<string> absent)
    {
        if (column is null) absent.Add(name);
    }

    private static void CheckType(ColumnSchema? column, bool time, DatabaseProvider provider)
    {
        if (column is null) return;
        var type = column.DataType ?? "";
        var lower = type.ToLowerInvariant();
        var ok = time
            ? lower.Contains("date") || lower.Contains("time") || lower.Contains("timestamp")
              // SQLite has no date type: a TEXT column is how dates are kept.
              || (provider == DatabaseProvider.Sqlite && (lower.Contains("text") || lower.Contains("char")))
            : lower.Contains("char") || lower.Contains("text") || lower.Contains("clob");
        if (!ok)
        {
            throw new SqlWriteGuardException(
                $"column '{column.Name}' has type '{type}', which cannot hold {(time ? "the timestamp" : "the identity")} Eling writes");
        }
    }

    private static string TimeLiteral(DateTimeOffset now) =>
        "'" + now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + "'";

    private static string IdentityLiteral(string identity)
    {
        if (string.IsNullOrWhiteSpace(identity))
        {
            throw new SqlWriteGuardException("no agent identity is configured to write into *_by columns");
        }
        if (identity.Any(char.IsControl))
        {
            throw new SqlWriteGuardException("the agent identity contains control characters");
        }
        return "'" + identity.Replace("'", "''") + "'";
    }

    /// <summary>Column names the INSERT assigns - its column list, or its SET clause.</summary>
    private static HashSet<string> AssignedInsert(SqlWritePlan plan)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var tokens = plan.Tokens;
        var tableIndex = 2;
        if (tableIndex + 1 < tokens.Count && IsPunct(tokens[tableIndex + 1], "("))
        {
            foreach (var slot in ColumnList(tokens, tableIndex + 1)) names.Add(slot.Name);
            return names;
        }

        var set = IndexOfWord(tokens, "set", 0, depth0: true);
        if (set >= 0)
        {
            foreach (var assignment in Assignments(tokens, set + 1, tokens.Count)) names.Add(assignment.Name);
            return names;
        }

        // No column list and no SET: there is no name to match a provenance
        // column against, so nothing counts as assigned.
        return names;
    }

    private static HashSet<string> AssignedUpdate(SqlWritePlan plan)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var set = IndexOfWord(plan.Tokens, "set", 0, depth0: true);
        if (set < 0) throw new SqlWriteGuardException("UPDATE must carry a SET clause");
        foreach (var assignment in Assignments(plan.Tokens, set + 1, plan.Tokens.Count)) names.Add(assignment.Name);
        return names;
    }

    private sealed record Replacement(
        int Start,
        int End,
        string Text);

    private sealed record ColumnSlot(
        string Name,
        int Index);

    private sealed record Assignment(
        string Name,
        int Start,
        int End);

    private static List<Replacement> ValuesRewrites(
        SqlWritePlan plan, Columns columns, string timeLiteral, string identityLiteral)
    {
        var tokens = plan.Tokens;
        var values = IndexOfWord(tokens, "values", 0, depth0: true);
        if (values < 0)
        {
            // INSERT ... SELECT: the values come from a query, so a literal
            // cannot be put in their place.
            if (columns.Any && Required(plan, columns).Count > 0)
            {
                throw new SqlWriteGuardException(
                    "INSERT ... SELECT cannot be stamped: use VALUES or SET so Eling can write the provenance columns");
            }
            return [];
        }

        var tableIndex = 2;
        var columnList = new List<ColumnSlot>();
        if (tableIndex + 1 < tokens.Count && IsPunct(tokens[tableIndex + 1], "("))
        {
            columnList = ColumnList(tokens, tableIndex + 1);
        }
        if (columnList.Count == 0)
        {
            throw new SqlWriteGuardException(
                "INSERT must name its columns so Eling can write the provenance columns");
        }

        var positions = columnList
            .Where(c => Targets(columns, c.Name))
            .ToDictionary(c => c.Index, c => LiteralFor(columns, c.Name, timeLiteral, identityLiteral));

        var rewrites = new List<Replacement>();
        var i = values + 1;
        while (i < tokens.Count)
        {
            if (!IsPunct(tokens[i], "(")) throw new SqlWriteGuardException("VALUES must be a list of tuples");
            var depth = 0;
            var start = i + 1;
            var slot = 0;
            for (var j = i; j < tokens.Count; j++)
            {
                if (IsPunct(tokens[j], "(")) { depth++; if (depth == 1) start = j + 1; continue; }
                if (IsPunct(tokens[j], ")"))
                {
                    depth--;
                    if (depth == 0)
                    {
                        EndSlot(slot, j);
                        i = j + 1;
                        break;
                    }
                    continue;
                }
                if (depth == 1 && IsPunct(tokens[j], ","))
                {
                    EndSlot(slot, j);
                    slot++;
                    start = j + 1;
                }
            }
            if (i < tokens.Count && !IsPunct(tokens[i], ",")) throw new SqlWriteGuardException("unreadable VALUES list");
            i++;

            void EndSlot(int index, int endToken)
            {
                if (positions.TryGetValue(index, out var literal))
                {
                    rewrites.Add(new Replacement(tokens[start].Start, tokens[endToken - 1].End, literal));
                }
            }
        }

        return rewrites;
    }

    private static List<Replacement> SetRewrites(
        SqlWritePlan plan, Columns columns, string timeLiteral, string identityLiteral)
    {
        var tokens = plan.Tokens;
        var set = IndexOfWord(tokens, "set", 0, depth0: true);
        if (set < 0) throw new SqlWriteGuardException("the statement must carry a SET clause");

        var rewrites = new List<Replacement>();
        foreach (var assignment in Assignments(tokens, set + 1, tokens.Count))
        {
            if (!Targets(columns, assignment.Name)) continue;
            rewrites.Add(new Replacement(
                tokens[assignment.Start].Start,
                tokens[assignment.End - 1].End,
                LiteralFor(columns, assignment.Name, timeLiteral, identityLiteral)));
        }
        return rewrites;
    }

    private static List<string> Required(SqlWritePlan plan, Columns columns) => plan.Verb switch
    {
        SqlWriteVerb.Insert => new[] { columns.CreatedAt, columns.CreatedBy, columns.UpdatedAt, columns.UpdatedBy }
            .Where(c => c is not null).Select(c => c!.Name).ToList(),
        SqlWriteVerb.Update => new[] { columns.UpdatedAt, columns.UpdatedBy }
            .Where(c => c is not null).Select(c => c!.Name).ToList(),
        _ => []
    };

    private static bool Targets(Columns columns, string name) =>
        new[] { columns.CreatedAt, columns.CreatedBy, columns.UpdatedAt, columns.UpdatedBy }
            .Any(c => c is not null && string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase));

    private static string LiteralFor(Columns columns, string name, string timeLiteral, string identityLiteral)
    {
        if (columns.CreatedAt is { } ca && string.Equals(ca.Name, name, StringComparison.OrdinalIgnoreCase)) return timeLiteral;
        if (columns.UpdatedAt is { } ua && string.Equals(ua.Name, name, StringComparison.OrdinalIgnoreCase)) return timeLiteral;
        return identityLiteral;
    }

    /// <summary>One parenthesised column list: its names and their positions.</summary>
    private static List<ColumnSlot> ColumnList(IReadOnlyList<SqlToken> tokens, int open)
    {
        var names = new List<ColumnSlot>();
        var depth = 0;
        for (var i = open; i < tokens.Count; i++)
        {
            if (IsPunct(tokens[i], "(")) { depth++; continue; }
            if (IsPunct(tokens[i], ")")) { depth--; if (depth == 0) return names; continue; }
            if (depth != 1) continue;
            if (tokens[i].Kind is SqlTokenKind.Word or SqlTokenKind.QuotedIdentifier)
            {
                names.Add(new ColumnSlot(tokens[i].Name, names.Count));
            }
            else if (!IsPunct(tokens[i], ","))
            {
                throw new SqlWriteGuardException("unreadable column list");
            }
        }
        throw new SqlWriteGuardException("unbalanced parentheses");
    }

    /// <summary>
    /// Assignments of a SET clause: column = expression, comma-separated.
    /// Yields the column name and the token range of the expression.
    /// </summary>
    private static IEnumerable<Assignment> Assignments(
        IReadOnlyList<SqlToken> tokens, int start, int end)
    {
        var i = start;
        while (i < end)
        {
            // The column may be qualified (t.col): the last name before '=' wins.
            var name = "";
            while (i < end && !IsPunct(tokens[i], "="))
            {
                if (tokens[i].Kind is SqlTokenKind.Word or SqlTokenKind.QuotedIdentifier) name = tokens[i].Name;
                i++;
            }
            if (i >= end) throw new SqlWriteGuardException("SET assignment without '='");
            i++;
            var exprStart = i;
            var depth = 0;
            while (i < end)
            {
                var token = tokens[i];
                if (IsPunct(token, "(")) depth++;
                else if (IsPunct(token, ")")) depth--;
                else if (depth == 0 && IsPunct(token, ",")) break;
                else if (depth == 0 && token.Kind == SqlTokenKind.Word && IsClauseWord(token.Text)) break;
                i++;
            }
            if (i == exprStart) throw new SqlWriteGuardException($"assignment to '{name}' has no value");
            yield return new Assignment(name, exprStart, i);
            if (i < end && IsPunct(tokens[i], ",")) i++;
        }
    }

    private static bool IsClauseWord(string word) =>
        word.Equals("where", StringComparison.OrdinalIgnoreCase)
        || word.Equals("order", StringComparison.OrdinalIgnoreCase)
        || word.Equals("limit", StringComparison.OrdinalIgnoreCase);

    private static int IndexOfWord(IReadOnlyList<SqlToken> tokens, string word, int start, bool depth0)
    {
        var depth = 0;
        for (var i = start; i < tokens.Count; i++)
        {
            var token = tokens[i];
            if (token.Kind == SqlTokenKind.Punctuation)
            {
                if (token.Text == "(") depth++;
                else if (token.Text == ")") depth--;
                continue;
            }
            if ((!depth0 || depth == 0) && token.Kind == SqlTokenKind.Word
                && string.Equals(token.Text, word, StringComparison.OrdinalIgnoreCase))
            {
                return i;
            }
        }
        return -1;
    }

    private static bool IsPunct(SqlToken token, string text) =>
        token.Kind == SqlTokenKind.Punctuation && token.Text == text;

    /// <summary>Applies the replacements back to front so earlier offsets stay valid.</summary>
    private static string Rewrite(string sql, List<Replacement> replacements)
    {
        var ordered = replacements.OrderByDescending(r => r.Start).ToList();
        var result = sql;
        var floor = int.MaxValue;
        foreach (var r in ordered)
        {
            if (r.End > floor) throw new SqlWriteGuardException("overlapping assignments cannot be stamped");
            result = result[..r.Start] + r.Text + result[r.End..];
            floor = r.Start;
        }
        return result;
    }
}
