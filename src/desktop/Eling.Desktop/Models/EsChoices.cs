using System.Collections.Generic;

namespace Eling.Desktop.Models;

/// <summary>The Discover choices of one index.</summary>
public sealed record EsChoices(
    bool IsFilterMode,
    bool IsOrLogic,
    string Lucene,
    int RangeIndex,
    IReadOnlyList<EsFilterRow> Filters,
    IReadOnlyList<string>? Columns);
