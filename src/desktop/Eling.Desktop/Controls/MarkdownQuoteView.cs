using Avalonia;
using Avalonia.Controls;
using Eling.Desktop.Formatting;

namespace Eling.Desktop.Controls;

/// <summary>A block quote: nested blocks behind a vertical bar.</summary>
public sealed class MarkdownQuoteView : Border, IMarkdownBlockView
{
    private readonly MarkdownBlockPanel _blocks = new();

    public MarkdownQuoteView()
    {
        BorderBrush = MarkdownTheme.QuoteBar;
        BorderThickness = new Thickness(3, 0, 0, 0);
        Padding = new Thickness(10, 2, 0, 2);
        Child = _blocks;
    }

    public bool TryUpdate(MarkdownNode node)
    {
        if (node.Kind != MarkdownNodeKind.Quote)
        {
            return false;
        }

        _blocks.Update(node.Children);
        return true;
    }
}
