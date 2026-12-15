using System;
using System.Collections.Generic;
using Eling.Core.Database;

namespace Eling.Desktop.Models;

/// <summary>One column of a table's schema, flattened for the Schema tab.</summary>
public sealed record DatabaseColumnRow(
    string Name,
    string Type,
    string Flags)
{
    public bool IsPrimaryKey => Flags.Contains("PK", StringComparison.Ordinal);

    public static DatabaseColumnRow From(ColumnSchema column)
    {
        var flags = new List<string>();
        if (column.IsPrimaryKey) flags.Add("PK");
        if (!column.IsNullable) flags.Add("NOT NULL");
        var type = column.MaxLength is > 0 ? $"{column.DataType}({column.MaxLength})" : column.DataType;
        return new DatabaseColumnRow(column.Name, type, string.Join(" \u00b7 ", flags));
    }
}
