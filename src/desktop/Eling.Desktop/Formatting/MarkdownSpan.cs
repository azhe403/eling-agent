namespace Eling.Desktop.Formatting;

/// <summary>A run of text with one style. <c>Link</c> is only ever an http or https address.</summary>
public sealed record MarkdownSpan(
    string Text,
    MarkdownTextStyle Style = MarkdownTextStyle.None,
    string? Link = null);
