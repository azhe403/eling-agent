using System;
using System.Collections.Generic;
using System.Text.Json;

namespace Eling.Desktop.Models;

public sealed record RedisDatabaseDto(
    int Index,
    long Keys,
    bool FromCache = false,
    DateTimeOffset? CachedAt = null);

public sealed record RedisPageDto(
    string Prefix,
    List<RedisNodeDto> Nodes,
    List<RedisKeyDto> Keys,
    long Cursor,
    int PageOffset,
    bool Complete,
    long Scanned,
    bool FromCache = false,
    DateTimeOffset? CachedAt = null);

public sealed record RedisNodeDto(
    string Segment,
    string Prefix);

public sealed record RedisKeyDto(
    string Key,
    string Type,
    long TtlSeconds,
    DateTimeOffset? ExpiresAt = null,
    bool Gone = false,
    bool Expired = false);

public sealed record RedisInspectDto(
    string Key,
    string Type,
    long TtlSeconds,
    DateTimeOffset? ExpiresAt,
    long Length,
    RedisValueDto Preview,
    bool FromCache = false,
    DateTimeOffset? CachedAt = null);

public sealed record RedisValueDto(
    string Kind,
    List<RedisEntryDto> Entries,
    bool Truncated);

public sealed record RedisEntryDto(
    string? Field,
    string? Value);

public sealed record RedisProbeDto(
    string Key,
    bool Exists,
    long TtlSeconds,
    DateTimeOffset? ExpiresAt);

public sealed record RedisKeyDeletedDto(
    bool Deleted);

public sealed record RedisPrefixPreviewDto(
    string Prefix,
    List<string> Keys,
    long Total,
    bool Truncated);

public sealed record RedisPrefixDeletedDto(
    long Deleted,
    bool Truncated);

public sealed record RedisCommandResultDto(
    string Kind,
    JsonElement? Value);
