using System.Collections.Generic;
using System.Text.Json;

namespace Eling.Desktop.Models;

public sealed record EsIndexDto(
    string Name,
    string Health,
    string Status,
    long DocsCount,
    long StoreSizeBytes);

public sealed record EsIndexDetailDto(
    string Name,
    JsonElement Mappings,
    JsonElement Settings,
    long DocsCount,
    long StoreSizeBytes);

public sealed record EsSearchDto(
    long Total,
    long TookMs,
    List<EsHitDto> Hits,
    JsonElement? Aggregations);

public sealed record EsHitDto(
    string Index,
    string Id,
    double? Score,
    JsonElement Source);

public sealed record EsHistogramDto(
    string Field,
    List<EsBucketDto> Buckets);

public sealed record EsBucketDto(
    long KeyMs,
    long DocCount);

public sealed record EsCountDto(
    long Count,
    long TookMs);
