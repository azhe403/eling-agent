using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using Eling.Core.Database;
using Eling.Desktop.Models;

namespace Eling.Desktop.Services;

/// <summary>The statements, filter choices and labels of the data view, as the dashboard builds them.</summary>
public static class TableSql
{
    private static readonly FilterOperator IsNull = new("isNull", "Is null");
    private static readonly FilterOperator IsNotNull = new("isNotNull", "Is not null");

    private static readonly FilterOperator[] BooleanOperators = [new("eq", "Equals"), new("neq", "Not equals"), IsNull, IsNotNull];

    private static readonly FilterOperator[] TextOperators =
    [
        new("contains", "Contains"), new("notContains", "Not contains"), new("startsWith", "Starts with"),
        new("endsWith", "Ends with"), new("eq", "Equals"), new("neq", "Not equals"), IsNull, IsNotNull
    ];

    private static readonly FilterOperator[] NumericOperators =
    [
        new("eq", "="), new("neq", "≠"), new("gt", ">"), new("gte", "≥"), new("lt", "<"), new("lte", "≤"), IsNull, IsNotNull
    ];

    private static readonly FilterOperator[] DateOperators =
    [
        new("eq", "On"), new("neq", "Not on"), new("gt", "After"), new("gte", "On or after"),
        new("lt", "Before"), new("lte", "On or before"), IsNull, IsNotNull
    ];

    public static IReadOnlyList<FilterOperator> Logics { get; } = [new("first", "First"), new("and", "And (AND)"), new("or", "Or (OR)")];

    public static IReadOnlyList<FilterOperator> OperatorsFor(string? dataType) => TypeWord(dataType) switch
    {
        "tinyint" or "bool" or "boolean" or "bit" => BooleanOperators,
        "date" or "datetime" or "timestamp" or "time" or "year" => DateOperators,
        var word when IsNumericWord(word) => NumericOperators,
        _ => TextOperators,
    };

    /// <summary>
    /// A value as it stands in a statement; only numbers go without quotes. MySQL reads a backslash
    /// as an escape, so one at the end would swallow the closing quote and change the statement.
    /// </summary>
    public static string Literal(string? provider, object? value, string? dataType)
    {
        if (value is null || value is JsonElement { ValueKind: JsonValueKind.Null }) return "NULL";
        if (value is JsonElement { ValueKind: JsonValueKind.Number } number) return number.GetRawText();
        if (value is JsonElement { ValueKind: JsonValueKind.True or JsonValueKind.False } flag) return flag.GetBoolean() ? "1" : "0";
        var text = value is JsonElement { ValueKind: JsonValueKind.String } element ? element.GetString()! : Convert.ToString(value, CultureInfo.InvariantCulture) ?? "";
        if (provider == "MySql") text = text.Replace("\\", "\\\\");
        return IsNumericWord(TypeWord(dataType)) && decimal.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out _)
            ? text
            : $"'{text.Replace("'", "''")}'";
    }

    public static string Where(string? provider, IEnumerable<GridCell> keyCells, IReadOnlyDictionary<string, string> columnTypes) =>
        string.Join(" AND ", keyCells.Select(cell =>
        {
            var literal = Literal(provider, cell.Value, columnTypes.GetValueOrDefault(cell.Column));
            var column = DatabaseSql.QuoteIdentifier(provider, cell.Column);
            return literal == "NULL" ? $"{column} IS NULL" : $"{column} = {literal}";
        }));

    /// <summary>The statement that prints the DDL, or null when the provider has none.</summary>
    public static string? DdlQuery(string? provider, string table) => provider switch
    {
        "MySql" => $"SHOW CREATE TABLE {DatabaseSql.QuoteIdentifier(provider, table)}",
        "Sqlite" => $"SELECT sql FROM sqlite_master WHERE type IN ('table', 'view') AND name = '{table.Replace("'", "''")}'",
        _ => null,
    };

    /// <summary>A CREATE TABLE statement rebuilt from the schema, for PostgreSQL.</summary>
    public static string DdlFromSchema(string? provider, TableSchema table)
    {
        if (table.Kind == "view") return "-- A view's defining query is not part of the schema snapshot.";
        string Quote(string name) => DatabaseSql.QuoteIdentifier(provider, name);

        var lines = table.Columns.Select(column =>
        {
            var type = string.IsNullOrEmpty(column.DataType) ? "text" : column.DataType;
            if (column.MaxLength is > 0 && !type.Contains('(')) type += $"({column.MaxLength})";
            return $"    {Quote(column.Name)} {type}{(column.IsNullable ? "" : " NOT NULL")}";
        }).ToList();
        var keys = table.Columns.Where(column => column.IsPrimaryKey).Select(column => Quote(column.Name)).ToList();
        if (keys.Count > 0) lines.Add($"    PRIMARY KEY ({string.Join(", ", keys)})");
        lines.AddRange(table.ForeignKeys.Select(key =>
            $"    CONSTRAINT {Quote($"fk_{table.Name}_{key.Column}")} FOREIGN KEY ({Quote(key.Column)}) REFERENCES {Quote(key.ReferencesTable)} ({Quote(key.ReferencesColumn)})"));

        var statements = new List<string> { $"CREATE TABLE {Quote(table.Name)} (\n{string.Join(",\n", lines)}\n);" };
        statements.AddRange(table.Indexes.Select(index =>
            $"CREATE {(index.IsUnique ? "UNIQUE " : "")}INDEX {Quote(index.Name)} ON {Quote(table.Name)} ({string.Join(", ", index.Columns.Select(Quote))});"));
        return string.Join("\n\n", statements);
    }

    /// <summary>The text of the cache pill, like "live · cached · just now · expires in 7d 0h".</summary>
    public static string CacheLabel(
        bool fromCache,
        DateTimeOffset? cachedAt,
        long? ttlSeconds,
        DateTimeOffset now)
    {
        var age = now - (cachedAt ?? now);
        var state = !fromCache ? "live · cached" : age.TotalMinutes >= 5 ? "stale" : "cached";
        var ageText = age.TotalMinutes < 1 ? "just now"
            : age.TotalHours < 1 ? $"{(int)age.TotalMinutes}m ago"
            : age.TotalDays < 1 ? $"{(int)age.TotalHours}h ago"
            : $"{(int)age.TotalDays}d ago";
        if (ttlSeconds is not { } ttl) return $"{state} · {ageText}";

        var left = (cachedAt ?? now).AddSeconds(ttl) - now;
        var expiry = left <= TimeSpan.Zero ? "expired"
            : left.Days > 0 ? $"expires in {left.Days}d {left.Hours}h"
            : left.Hours > 0 ? $"expires in {left.Hours}h {left.Minutes}m"
            : $"expires in {left.Minutes}m";
        return $"{state} · {ageText} · {expiry}";
    }

    private static string TypeWord(string? dataType) =>
        (dataType ?? "").Trim().ToLowerInvariant().Split([' ', '(']).First();

    private static bool IsNumericWord(string word) =>
        word is "int" or "integer" or "smallint" or "mediumint" or "bigint" or "decimal" or "numeric" or "float" or "double" or "real";
}
