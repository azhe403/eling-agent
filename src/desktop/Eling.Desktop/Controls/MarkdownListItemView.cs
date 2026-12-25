using Avalonia;
using Avalonia.Controls;
using Eling.Desktop.Formatting;

namespace Eling.Desktop.Controls;

/// <summary>A list item: its bullet, number or checkbox beside its nested blocks.</summary>
public sealed class MarkdownListItemView : Grid, IMarkdownBlockView
{
    private readonly TextBlock _marker = new()
    {
        MinWidth = 16,
        Margin = new Thickness(2, 0, 6, 0),
        FontFamily = MarkdownTheme.BodyFont,
        FontSize = MarkdownTheme.BodyFontSize,
        Foreground = MarkdownTheme.MutedText
    };

    private readonly MarkdownBlockPanel _blocks = new() { Spacing = 3 };

    public MarkdownListItemView()
    {
        ColumnDefinitions = new ColumnDefinitions("Auto,*");
        SetColumn(_blocks, 1);
        Children.Add(_marker);
        Children.Add(_blocks);
    }

    public bool TryUpdate(MarkdownNode node)
    {
        if (node.Kind != MarkdownNodeKind.ListItem)
        {
            return false;
        }

        _marker.Text = node.Marker;
        _blocks.Update(node.Children);
        return true;
    }
}
