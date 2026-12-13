namespace Eling.Desktop.Models;

/// <summary>
/// One row in the codebase result list, whatever shape it came from: a content
/// hit carries its snippet and line range, a file row carries its chunk count
/// and index time. The view renders one template for both, and the viewer only
/// needs the file identity.
/// </summary>
public sealed record CodebaseResultRow(
    string ProjectRoot,
    string Path,
    int? StartLine,
    int? EndLine,
    string? Content,
    double? Score,
    int? ChunkCount,
    string? LastIndexedAt,
    string? WorkspaceBadge)
{
    public bool IsContentHit => StartLine is not null;

    public bool HasSnippet => !string.IsNullOrWhiteSpace(Content);

    public bool HasWorkspaceBadge => !string.IsNullOrWhiteSpace(WorkspaceBadge);

    public string Subtitle
    {
        get
        {
            if (IsContentHit)
            {
                return $"line {StartLine}\u2013{EndLine} \u00b7 score {(Score ?? 0):0.00}";
            }

            var chunks = ChunkCount ?? 0;
            return $"{chunks} {(chunks == 1 ? "chunk" : "chunks")} \u00b7 indexed {LastIndexedAt ?? "\u2014"}";
        }
    }

    public CodebaseSelectedFile ToSelectedFile() => new(ProjectRoot, Path, StartLine, EndLine);
}
