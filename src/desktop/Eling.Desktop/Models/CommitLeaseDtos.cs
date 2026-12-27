using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace Eling.Desktop.Models;

/// <summary>Every lease the backend knows: the whole state, not a change.</summary>
public sealed record CommitLeaseSnapshotDto(
    [property: JsonPropertyName("commit_leases")] List<CommitLeaseDto>? Active,
    [property: JsonPropertyName("recently_released")] List<ReleasedLeaseDto>? Released);

/// <summary>A lease a session holds now.</summary>
public sealed record CommitLeaseDto(
    [property: JsonPropertyName("lease_id")] string LeaseId,
    [property: JsonPropertyName("caller_id")] string CallerId,
    [property: JsonPropertyName("branch")] string? Branch,
    [property: JsonPropertyName("since")] DateTimeOffset Since,
    [property: JsonPropertyName("last_heartbeat")] DateTimeOffset LastHeartbeat,
    [property: JsonPropertyName("lease_age_seconds")] double AgeSeconds,
    [property: JsonPropertyName("ttl_seconds")] int TtlSeconds,
    [property: JsonPropertyName("paths")] List<string>? Paths,
    [property: JsonPropertyName("description")] string? Description,
    [property: JsonPropertyName("checkout")] string Checkout);

/// <summary>A lease that ended a short while ago.</summary>
public sealed record ReleasedLeaseDto(
    [property: JsonPropertyName("lease_id")] string LeaseId,
    [property: JsonPropertyName("caller_id")] string CallerId,
    [property: JsonPropertyName("branch")] string? Branch,
    [property: JsonPropertyName("since")] DateTimeOffset Since,
    [property: JsonPropertyName("released_at")] DateTimeOffset? ReleasedAt,
    [property: JsonPropertyName("release_reason")] string? Reason,
    [property: JsonPropertyName("paths")] List<string>? Paths,
    [property: JsonPropertyName("description")] string? Description,
    [property: JsonPropertyName("checkout")] string Checkout);
