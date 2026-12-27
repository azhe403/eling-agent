using System;
using System.Collections.Generic;

namespace Eling.Desktop.Models;

/// <summary>
/// One state snapshot of a change entry: content, tags, status and memory
/// source are the only state the audit trail is allowed to keep.
/// </summary>
public sealed record AuditMetadataDto(
    string? Content,
    IReadOnlyList<string>? Tags,
    string? Status,
    string? MemorySource);

/// <summary>
/// One audit entry as GET /api/audit/{changes|access} returns it: the event
/// detail every entry carries, plus the change-only state snapshots and the
/// access-only read detail. Null members are simply absent for the other
/// trail, so both trails share this one shape.
/// </summary>
public sealed record AuditEventDto(
    DateTimeOffset Timestamp,
    string Trail,
    string Category,
    string Action,
    string Actor,
    string Source,
    string Outcome,
    string? Scope,
    string? ProjectRoot,
    string? Target,
    int? DurationMs,
    AuditMetadataDto? Metadata,
    AuditMetadataDto? PreviousMetadata,
    string? Query,
    int? ResultCount,
    string? Path,
    long? ByteSize,
    int? Matches);

/// <summary>
/// One page of the audit trail, newest first. <see cref="NextCursor"/> is the
/// timestamp the next page continues below and is null once the window is
/// exhausted; the echoed window lets the page say exactly what it shows.
/// </summary>
public sealed record AuditEventListDto(
    IReadOnlyList<AuditEventDto> Items,
    string? NextCursor,
    DateTimeOffset From,
    DateTimeOffset To,
    int Limit);

/// <summary>The actor and action names that occur in a time window.</summary>
public sealed record AuditFilterValuesDto(
    IReadOnlyList<string> Actors,
    IReadOnlyList<string> Actions);
