using System.Collections.Generic;

namespace Eling.Desktop.Models;

/// <summary>One document of the grid: its cells and the whole source.</summary>
public sealed record EsDocumentRow(
    string Id,
    IReadOnlyList<string> Cells,
    string Source);
