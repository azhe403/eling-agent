using System.Collections.Generic;

namespace Eling.Desktop.Models;

/// <summary>
/// GET /api/logs/read: the tailed, filtered window over the merged log
/// segments, with the totals the footer reports.
/// </summary>
public sealed record LogReadDto(
    string? File,
    int TotalLines,
    int FilteredTotal,
    int Returned,
    List<string>? Lines);
