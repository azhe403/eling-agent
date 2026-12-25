using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Media;
using Eling.Desktop.Formatting;
using Microsoft.Extensions.Logging;

namespace Eling.Desktop.Controls;

/// <summary>
/// Selectable text of a paragraph, heading or table cell. Links and inline code are
/// plain runs, not embedded controls, so they stay part of the selection.
/// </summary>
public sealed class MarkdownTextBlock : SelectableTextBlock, IMarkdownBlockView
{
    private static readonly Cursor LinkCursor = new(StandardCursorType.Hand);

    private readonly MarkdownNodeKind _kind;
    private IReadOnlyList<MarkdownSpan> _spans = [];
    private string? _pressedLink;
    private string? _hoveredLink;

    public MarkdownTextBlock(MarkdownNodeKind kind, bool isTableHeader = false)
    {
        _kind = kind;
        FontFamily = MarkdownTheme.BodyFont;
        FontSize = MarkdownTheme.BodyFontSize;
        Foreground = MarkdownTheme.Text;
        TextWrapping = TextWrapping.Wrap;
        if (isTableHeader || kind == MarkdownNodeKind.Heading)
        {
            FontWeight = FontWeight.SemiBold;
        }
    }

    protected override Type StyleKeyOverride => typeof(SelectableTextBlock);

    public bool TryUpdate(MarkdownNode node)
    {
        if (node.Kind != _kind)
        {
            return false;
        }

        if (_kind == MarkdownNodeKind.Heading)
        {
            FontSize = MarkdownTheme.HeadingFontSize(node.HeadingLevel);
        }

        TextAlignment = node.Alignment switch
        {
            MarkdownCellAlignment.Center => TextAlignment.Center,
            MarkdownCellAlignment.Right => TextAlignment.Right,
            _ => TextAlignment.Left
        };
        UpdateRuns(node.Spans);
        return true;
    }

    private void UpdateRuns(IReadOnlyList<MarkdownSpan> spans)
    {
        var inlines = Inlines ??= new InlineCollection();
        for (var i = 0; i < spans.Count; i++)
        {
            if (i >= inlines.Count)
            {
                inlines.Add(CreateRun(spans[i]));
            }
            else if (spans[i] with { Text = _spans[i].Text } != _spans[i])
            {
                inlines[i] = CreateRun(spans[i]);
            }
            else if (spans[i].Text != _spans[i].Text)
            {
                ((Run)inlines[i]).Text = spans[i].Text;
            }
        }

        while (inlines.Count > spans.Count)
        {
            inlines.RemoveAt(inlines.Count - 1);
        }

        _spans = spans;
    }

    private static Run CreateRun(MarkdownSpan span)
    {
        var run = new Run(span.Text);
        if (span.Style.HasFlag(MarkdownTextStyle.Bold))
        {
            run.FontWeight = FontWeight.SemiBold;
        }

        if (span.Style.HasFlag(MarkdownTextStyle.Italic))
        {
            run.FontStyle = FontStyle.Italic;
        }

        if (span.Style.HasFlag(MarkdownTextStyle.Code))
        {
            run.FontFamily = MarkdownTheme.CodeFont;
            run.FontSize = MarkdownTheme.CodeFontSize;
            run.Foreground = MarkdownTheme.InlineCodeText;
            run.Background = MarkdownTheme.InlineCodeBackground;
        }

        var decorations = new TextDecorationCollection();
        if (span.Style.HasFlag(MarkdownTextStyle.Strikethrough))
        {
            decorations.AddRange(Avalonia.Media.TextDecorations.Strikethrough);
        }

        if (span.Link is not null)
        {
            run.Foreground = MarkdownTheme.Link;
            decorations.AddRange(Avalonia.Media.TextDecorations.Underline);
        }

        if (decorations.Count > 0)
        {
            run.TextDecorations = decorations;
        }

        return run;
    }

    /// <summary>The link under a point in this control, or null.</summary>
    public string? LinkAt(Point point)
    {
        if (!_spans.Any(span => span.Link is not null))
        {
            return null;
        }

        var hit = TextLayout.HitTestPoint(point - new Point(Padding.Left, Padding.Top));
        if (!hit.IsInside)
        {
            return null;
        }

        var end = 0;
        foreach (var span in _spans)
        {
            end += span.Text.Length;
            if (hit.TextPosition < end)
            {
                return span.Link;
            }
        }

        return null;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        SetHoveredLink(LinkAt(e.GetPosition(this)));
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        SetHoveredLink(null);
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        _pressedLink = e.GetCurrentPoint(this).Properties.IsLeftButtonPressed ? LinkAt(e.GetPosition(this)) : null;
        base.OnPointerPressed(e);
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        var link = _pressedLink;
        _pressedLink = null;

        // Dragging across a link selects its text and must not open it.
        if (link is not null && SelectionStart == SelectionEnd && link == LinkAt(e.GetPosition(this)))
        {
            OpenLink(link);
        }
    }

    private void SetHoveredLink(string? link)
    {
        if (link == _hoveredLink)
        {
            return;
        }

        _hoveredLink = link;
        ToolTip.SetTip(this, link);
        if (link is null)
        {
            ClearValue(CursorProperty);
        }
        else
        {
            Cursor = LinkCursor;
        }
    }

    private async void OpenLink(string link)
    {
        try
        {
            if (MarkdownLinkPolicy.Normalize(link) is { } address
                && TopLevel.GetTopLevel(this) is { } topLevel
                && !await topLevel.Launcher.LaunchUriAsync(new Uri(address)))
            {
                MarkdownLog.Current?.LogWarning("The system browser did not open a chat link");
            }
        }
        catch (Exception ex)
        {
            MarkdownLog.Current?.LogWarning(ex, "Opening a chat link failed");
        }
    }
}
