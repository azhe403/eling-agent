namespace Eling.Desktop.Formatting;

/// <summary>
/// One block of a parsed markdown message. It holds only what the view draws, so
/// comparing two nodes tells whether an existing control can be kept as it is.
/// </summary>
public sealed class MarkdownNode
{
    public required MarkdownNodeKind Kind { get; init; }

    /// <summary>Styled text of a paragraph, heading or table cell.</summary>
    public IReadOnlyList<MarkdownSpan> Spans { get; init; } = [];

    /// <summary>Nested blocks, list items, table rows or row cells.</summary>
    public IReadOnlyList<MarkdownNode> Children { get; init; } = [];

    /// <summary>Verbatim content of a code block.</summary>
    public string Code { get; init; } = string.Empty;

    public string Language { get; init; } = string.Empty;

    /// <summary>Bullet, number or checkbox drawn in front of a list item.</summary>
    public string Marker { get; init; } = string.Empty;

    /// <summary>Null when the list item is not a task.</summary>
    public bool? IsChecked { get; init; }

    public int HeadingLevel { get; init; }

    public MarkdownCellAlignment Alignment { get; init; }

    public string PlainText => string.Concat(Spans.Select(span => span.Text));

    public static MarkdownNode PlainParagraph(string text) => new()
    {
        Kind = MarkdownNodeKind.Paragraph,
        Spans = [new MarkdownSpan(text)]
    };

    public bool ContentEquals(MarkdownNode other)
    {
        if (ReferenceEquals(this, other))
        {
            return true;
        }

        if (Kind != other.Kind
            || HeadingLevel != other.HeadingLevel
            || Alignment != other.Alignment
            || IsChecked != other.IsChecked
            || Marker != other.Marker
            || Language != other.Language
            || Code != other.Code
            || Children.Count != other.Children.Count
            || !Spans.SequenceEqual(other.Spans))
        {
            return false;
        }

        for (var i = 0; i < Children.Count; i++)
        {
            if (!Children[i].ContentEquals(other.Children[i]))
            {
                return false;
            }
        }

        return true;
    }
}
