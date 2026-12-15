using System.Collections.Generic;
using System.Linq;
using Eling.Desktop.Services;

namespace Eling.Desktop.Models;

/// <summary>One row of a query result, already formatted for display.</summary>
public sealed record DatabaseResultRow(IReadOnlyList<string> Cells)
{
    public static DatabaseResultRow From(IReadOnlyList<object?> cells) =>
        new(cells.Select(DatabaseSql.Format).ToList());
}
