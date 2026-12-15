using System;
using System.Collections.Generic;

namespace Eling.Desktop.Models;

public sealed record DatabaseBrowseResultDto(
    IReadOnlyList<string> Columns,
    IReadOnlyList<IReadOnlyList<object?>> Rows,
    bool Truncated,
    long Total,
    bool FromCache,
    DateTimeOffset? CachedAt,
    long? CacheTtlSeconds = null);
