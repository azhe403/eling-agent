namespace Eling.Desktop.Formatting;

/// <summary>
/// Parsed blocks plus the last place parsing can restart when text is appended:
/// <c>RestartOffset</c> in the parsed text, which is where block <c>RestartIndex</c> begins.
/// </summary>
public sealed record MarkdownParseResult(
    IReadOnlyList<MarkdownNode> Nodes,
    bool HasLinkDefinitions,
    int RestartOffset,
    int RestartIndex);
