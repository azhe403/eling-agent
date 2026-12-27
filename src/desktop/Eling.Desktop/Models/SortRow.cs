using System.Collections.Generic;

namespace Eling.Desktop.Models;

/// <summary>One column the rows are sorted by.</summary>
public sealed class SortRow(IReadOnlyList<string> columns, string column, bool isDescending = false)
{
    public IReadOnlyList<string> Columns { get; } = columns;

    public static IReadOnlyList<FilterOperator> Orders { get; } = [new("asc", "Ascending"), new("desc", "Descending")];

    public string Column { get; set; } = column;

    public FilterOperator Order { get; set; } = Orders[isDescending ? 1 : 0];

    public object Payload() => new { column = Column, order = Order.Value };
}
