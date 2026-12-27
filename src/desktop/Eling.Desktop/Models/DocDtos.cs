using System.Collections.Generic;

namespace Eling.Desktop.Models;

/// <summary>One document. The list names its id <c>docId</c>, the read answer <c>id</c>.</summary>
public sealed record DocItemDto(
    string? Id,
    string? DocId,
    string WorkspaceId,
    string Path,
    string Kind,
    string Title,
    int Status,
    string? Topic,
    int Order,
    bool Archived,
    int StepsTotal,
    int StepsDone,
    string? MTime,
    string? SupersededBy,
    bool FrontMatterError,
    string? FrontMatterErrorMessage)
{
    public string Key => Id ?? DocId ?? "";
}

public sealed record DocTopicGroupDto(
    string? Topic,
    List<DocItemDto> Documents);

public sealed record DocListDto(
    List<DocTopicGroupDto>? Topics,
    int Total);

public sealed record DocSectionDto(
    string Anchor,
    string Heading,
    int Level,
    int LineStart,
    int LineEnd,
    int Status,
    string? Annotation,
    int StepsTotal,
    int StepsDone);

public sealed record DocReferenceDto(
    string Anchor,
    string RawText,
    string RefKind,
    bool Resolved,
    string? ResolvedPath,
    int? ResolvedLine,
    string? ResolvedAt);

public sealed record DocReadDto(
    DocItemDto Document,
    List<DocSectionDto>? Sections,
    List<DocReferenceDto>? References,
    string? Content);

public sealed record DocSaveDto(
    string RelPath,
    string Content,
    string Kind,
    string? Topic,
    string Status,
    int Order);
