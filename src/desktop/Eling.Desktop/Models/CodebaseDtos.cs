using System.Collections.Generic;

namespace Eling.Desktop.Models;

/// <summary>GET /api/codebase/status - the index tiles for one scope.</summary>
public sealed record CodebaseStatusDto(
    string? Scope,
    int ProjectCount,
    IReadOnlyList<string>? Roots,
    int Files,
    int Chunks,
    string? LastIndexedAt,
    bool WatcherActive,
    string? DbPath);

/// <summary>The stats block every search answer carries.</summary>
public sealed record CodebaseSearchStatsDto(
    long TookMs,
    int Hits,
    int TotalHits,
    int Files,
    int Chunks,
    int Workspaces,
    int WorkspacesWithHits);

/// <summary>One content hit: the matching snippet and its line range.</summary>
public sealed record CodebaseHitDto(
    string ProjectRoot,
    string Path,
    int StartLine,
    int EndLine,
    string Content,
    double Score);

/// <summary>One indexed file row (top listing and path/file scopes).</summary>
public sealed record CodebaseFileResultDto(
    string ProjectRoot,
    string Path,
    int ChunkCount,
    string? LastIndexedAt);

/// <summary>
/// One search answer, already split by row shape: content hits or file rows,
/// whichever the backend mode says the payload carries.
/// </summary>
public sealed record CodebaseSearchResponseDto(
    string? Query,
    int Limit,
    string? Scope,
    string? Mode,
    IReadOnlyList<CodebaseHitDto> Hits,
    IReadOnlyList<CodebaseFileResultDto> Files,
    CodebaseSearchStatsDto? Stats);
