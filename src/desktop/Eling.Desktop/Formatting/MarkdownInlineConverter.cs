using Markdig.Extensions.TaskLists;
using Markdig.Syntax.Inlines;

namespace Eling.Desktop.Formatting;

/// <summary>Flattens Markdig's inline tree into the styled spans a text block shows.</summary>
public static class MarkdownInlineConverter
{
    public static IReadOnlyList<MarkdownSpan> Convert(ContainerInline? inline)
    {
        var spans = new List<MarkdownSpan>();
        if (inline is not null)
        {
            AppendChildren(spans, inline, MarkdownTextStyle.None, link: null);
        }

        return spans;
    }

    private static void AppendChildren(
        List<MarkdownSpan> spans,
        ContainerInline container,
        MarkdownTextStyle style,
        string? link)
    {
        foreach (var child in container)
        {
            Append(spans, child, style, link);
        }
    }

    private static void Append(List<MarkdownSpan> spans, Inline inline, MarkdownTextStyle style, string? link)
    {
        switch (inline)
        {
            case LiteralInline literal:
                var text = literal.Content.ToString();
                AddText(spans, literal.PreviousSibling is TaskList ? text.TrimStart() : text, style, link);
                break;
            case CodeInline code:
                AddText(spans, code.Content, style | MarkdownTextStyle.Code, link);
                break;
            case EmphasisInline emphasis:
                AppendChildren(spans, emphasis, style | StyleOf(emphasis), link);
                break;
            case LinkInline target:
                AppendLink(spans, target, style, link);
                break;
            case AutolinkInline auto:
                AddText(spans, auto.Url, style, link ?? (auto.IsEmail ? null : MarkdownLinkPolicy.Normalize(auto.Url)));
                break;
            case LineBreakInline:
                AddText(spans, "\n", style, link);
                break;
            case HtmlEntityInline entity:
                AddText(spans, entity.Transcoded.ToString(), style, link);
                break;
            case HtmlInline html:
                AddText(spans, html.Tag, style, link);
                break;
            case TaskList:
                break;
            case DelimiterInline delimiter:
                AddText(spans, delimiter.ToLiteral(), style, link);
                AppendChildren(spans, delimiter, style, link);
                break;
            case ContainerInline container:
                AppendChildren(spans, container, style, link);
                break;
            default:
                AddText(spans, inline.ToString() ?? string.Empty, style, link);
                break;
        }
    }

    private static void AppendLink(List<MarkdownSpan> spans, LinkInline target, MarkdownTextStyle style, string? link)
    {
        var url = target.GetDynamicUrl?.Invoke() ?? target.Url;
        var effective = link ?? MarkdownLinkPolicy.Normalize(url);
        var before = spans.Count;

        AppendChildren(spans, target, style, effective);

        // An image without alt text, or an empty label, would otherwise vanish.
        if (spans.Count == before)
        {
            AddText(spans, url ?? string.Empty, style, effective);
        }
    }

    private static MarkdownTextStyle StyleOf(EmphasisInline emphasis)
    {
        if (emphasis.DelimiterChar == '~')
        {
            return MarkdownTextStyle.Strikethrough;
        }

        return emphasis.DelimiterCount >= 2 ? MarkdownTextStyle.Bold : MarkdownTextStyle.Italic;
    }

    private static void AddText(List<MarkdownSpan> spans, string text, MarkdownTextStyle style, string? link)
    {
        if (text.Length > 0)
        {
            spans.Add(new MarkdownSpan(text, style, link));
        }
    }
}
