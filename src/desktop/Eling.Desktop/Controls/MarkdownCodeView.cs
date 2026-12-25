using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Eling.Desktop.Formatting;
using Eling.Desktop.Models;

namespace Eling.Desktop.Controls;

/// <summary>A code block with its language label and a Copy button.</summary>
public sealed class MarkdownCodeView : Border, IMarkdownBlockView
{
    private readonly TextBlock _language = new()
    {
        FontSize = 11,
        FontWeight = FontWeight.SemiBold,
        Foreground = MarkdownTheme.MutedText,
        VerticalAlignment = VerticalAlignment.Center
    };

    private readonly SelectableTextBlock _code = new()
    {
        FontSize = MarkdownTheme.CodeFontSize,
        FontFamily = MarkdownTheme.CodeFont,
        Foreground = MarkdownTheme.CodeText,
        TextWrapping = TextWrapping.Wrap,
        VerticalAlignment = VerticalAlignment.Top
    };

    private MessageBlock _block = new(MessageBlockType.Code, string.Empty);

    public MarkdownCodeView()
    {
        Background = MarkdownTheme.CodeBackground;
        BorderBrush = MarkdownTheme.Border;
        BorderThickness = new Thickness(1);
        CornerRadius = new CornerRadius(6);
        Padding = new Thickness(10, 8);

        var copy = new Button { Content = "📋 Copy", FontSize = 10, Padding = new Thickness(6, 2) };
        copy.Classes.Add("subtle");
        copy.Click += (_, _) => _block.CopyToClipboard();
        Grid.SetColumn(copy, 1);

        var separator = new Border { Height = 1, Background = MarkdownTheme.Separator, Margin = new Thickness(0, 4) };
        Child = new StackPanel
        {
            Children =
            {
                new Grid
                {
                    ColumnDefinitions = new ColumnDefinitions("*,Auto"),
                    Margin = new Thickness(0, 0, 0, 6),
                    Children = { _language, copy }
                },
                separator,
                _code
            }
        };
    }

    public bool TryUpdate(MarkdownNode node)
    {
        if (node.Kind != MarkdownNodeKind.Code)
        {
            return false;
        }

        _block = new MessageBlock(MessageBlockType.Code, node.Code, node.Language);
        _language.Text = _block.LanguageDisplay;
        _code.Text = node.Code;
        return true;
    }
}
