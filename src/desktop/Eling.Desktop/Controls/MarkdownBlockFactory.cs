using Avalonia;
using Avalonia.Controls;
using Eling.Desktop.Formatting;

namespace Eling.Desktop.Controls;

/// <summary>Creates the control for a markdown block.</summary>
internal static class MarkdownBlockFactory
{
    public static Control Create(MarkdownNode node)
    {
        if (node.Kind == MarkdownNodeKind.Rule)
        {
            return new Border { Height = 1, Background = MarkdownTheme.QuoteBar, Margin = new Thickness(0, 4) };
        }

        Control control = node.Kind switch
        {
            MarkdownNodeKind.Code => new MarkdownCodeView(),
            MarkdownNodeKind.List => new MarkdownBlockPanel { Spacing = 3 },
            MarkdownNodeKind.ListItem => new MarkdownListItemView(),
            MarkdownNodeKind.Quote => new MarkdownQuoteView(),
            MarkdownNodeKind.Table => new MarkdownTableView(),
            _ => new MarkdownTextBlock(node.Kind)
        };
        ((IMarkdownBlockView)control).TryUpdate(node);
        return control;
    }
}
