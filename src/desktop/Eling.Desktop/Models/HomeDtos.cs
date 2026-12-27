using System.Collections.Generic;

namespace Eling.Desktop.Models;

public sealed record MemoryStatsDto(
    int Total,
    Dictionary<string, int>? ByType);

public sealed record BackendHealthDto(
    string? Status,
    int Pid);
