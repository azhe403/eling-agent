using System.Collections.Generic;

namespace Eling.Desktop.Models;

/// <summary>One row of the data grid, with the values as the server sent them.</summary>
public sealed class GridRow
{
    public List<GridCell> Cells { get; } = [];
}
