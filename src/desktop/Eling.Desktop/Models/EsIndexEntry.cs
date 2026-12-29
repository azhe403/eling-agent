using System.Collections.Generic;
using System.Linq;

namespace Eling.Desktop.Models;

/// <summary>One line of the index list: a lone index, or a family shown as one data-view row.</summary>
public sealed record EsIndexEntry
{
    public required string Key { get; init; }

    public required string Label { get; init; }

    public required IReadOnlyList<EsIndexDto> Indices { get; init; }

    public required bool IsGroup { get; init; }

    /// <summary>The family's total docs; null when any member's count was withheld, never a partial sum.</summary>
    public long? DocsCount => Indices.Any(index => index.DocsCount is null) ? null : Indices.Sum(index => index.DocsCount ?? 0);
}
