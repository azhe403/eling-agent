using System.Collections.Generic;

namespace Eling.Desktop.Models;

/// <summary>One workspace's outcome inside a rebuild job.</summary>
public sealed record CodebaseRebuildProjectResultDto(
    string ProjectRoot,
    bool Ok,
    int Files,
    int Chunks,
    int Skipped,
    int Deleted,
    string? Error);

/// <summary>
/// Immutable snapshot of one rebuild job: the POST answer, the status
/// endpoint, and every frame of the rebuild SSE stream.
/// </summary>
public sealed record CodebaseRebuildProgressDto(
    string? JobId,
    string? Scope,
    bool Full,
    bool IsRunning,
    int Done,
    int Total,
    IReadOnlyList<string>? SkippedRoots,
    string? CurrentProject,
    IReadOnlyList<CodebaseRebuildProjectResultDto>? Results,
    string? Error);
