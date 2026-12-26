using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Eling.Desktop.Controls;

namespace Eling.Desktop.Tests;

/// <summary>The controls behind a message must survive streaming, or the transcript flickers and loses its selection.</summary>
[Collection(AvaloniaCollection.Name)]
public class MarkdownMessageViewTests
{
    private static MarkdownBlockPanel Blocks(MarkdownMessageView view) => Assert.IsType<MarkdownBlockPanel>(view.Content);

    [Fact]
    public void Source_EveryBlockType_GetsItsControl()
    {
        var view = new MarkdownMessageView
        {
            Source = "# T\n\ntext\n\n- a\n  1. b\n\n> q\n\n---\n\n| a |\n|---|\n| 1 |\n\n```cs\nx\n```"
        };

        Assert.Equal(
            [
                typeof(MarkdownTextBlock), typeof(MarkdownTextBlock), typeof(MarkdownBlockPanel), typeof(MarkdownQuoteView),
                typeof(Border), typeof(MarkdownTableView), typeof(MarkdownCodeView)
            ],
            Blocks(view).Children.Select(child => child.GetType()));
        Assert.IsAssignableFrom<SelectableTextBlock>(Blocks(view).Children[0]);
    }

    [Theory]
    [InlineData("# T\n\n", "tail", " grows")]
    [InlineData("# T\n\n", "```cs\nvar", " x = 1;\n```")]
    [InlineData("# T\n\n", "- a\n- b", "c\n- d")]
    [InlineData("# T\n\n", "| a | b |\n|---|---|\n| 1", " | 2 |\n| 3 | 4 |")]
    [InlineData("# T\n\n", "> quote", " more")]
    public void Source_Growing_KeepsTheExistingControls(string finished, string tail, string added)
    {
        var view = new MarkdownMessageView { Source = finished + tail };
        var before = Blocks(view).Children.ToList();

        view.Source += added;

        Assert.Equal(2, before.Count);
        Assert.Equal(before, Blocks(view).Children);
    }

    [Fact]
    public void Source_GrowingList_KeepsFinishedItems()
    {
        var view = new MarkdownMessageView { Source = "- a\n- b" };
        var list = Assert.IsType<MarkdownBlockPanel>(Assert.Single(Blocks(view).Children));
        var before = list.Children.ToList();

        view.Source += "\n- c";

        Assert.Equal(before, list.Children.Take(2));
        Assert.Equal(3, list.Children.Count);
    }

    [Fact]
    public void Source_ChangingShape_ReplacesAndRemovesControls()
    {
        var view = new MarkdownMessageView { Source = "one\n\n| a | b |\n|---|---|\n| 1 | 2 |\n\nthree" };

        view.Source = "```\ncode\n```";
        Assert.IsType<MarkdownCodeView>(Assert.Single(Blocks(view).Children));

        view.Source = null;
        Assert.Empty(Blocks(view).Children);
    }

    [Fact]
    public void Source_EveryPrefix_RendersTheFinalText()
    {
        const string text = "a **b** `c`\n\n| x | y |\n|---|---|\n| [l](https://example.com) | 2 |\n\ndone ~~now~~";
        var view = new MarkdownMessageView();
        for (var length = 0; length <= text.Length; length++)
        {
            view.Source = text[..length];
        }

        Assert.Equal("a b c", TextOf(Blocks(view).Children[0]));
        Assert.Equal("done now", TextOf(Blocks(view).Children[^1]));
    }

    private static string TextOf(Control control) =>
        string.Concat(Assert.IsType<MarkdownTextBlock>(control).Inlines!.OfType<Run>().Select(run => run.Text));
}
