using System.Collections.Generic;

namespace Eling.Desktop.Models;

/// <summary>One indexed chunk of a file, in line order.</summary>
public sealed record CodebaseChunkDto(
    int StartLine,
    int EndLine,
    string Content);

/// <summary>GET /api/codebase/file - every chunk the index holds for one file.</summary>
public sealed record CodebaseFileDetailDto(
    string ProjectRoot,
    string Path,
    long Size,
    string? LastIndexedAt,
    IReadOnlyList<CodebaseChunkDto>? Chunks);

/// <summary>
/// GET /api/codebase/file/content - one file read whole from disk. Status is
/// ok | notFound | tooLarge | binary | unreadable; Content is set only for ok.
/// </summary>
public sealed record CodebaseFileContentDto(
    string ProjectRoot,
    string Path,
    string? Status,
    long Size,
    string? Content);

/// <summary>A file opened in the viewer, named by the row that opened it.</summary>
public sealed record CodebaseSelectedFile(
    string ProjectRoot,
    string Path,
    int? StartLine = null,
    int? EndLine = null);
