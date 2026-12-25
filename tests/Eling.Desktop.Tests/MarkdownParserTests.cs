using System.Diagnostics;
using System.Text;
using Eling.Desktop.Formatting;

namespace Eling.Desktop.Tests;

/// <summary>Each markdown construct an assistant message may contain, and what the view receives for it.</summary>
public class MarkdownParserTests
{
    private static MarkdownNode Single(string markdown) => Assert.Single(MarkdownParser.Parse(markdown).Nodes);

    [Theory]
    [InlineData("# Title", 1)]
    [InlineData("### Title", 3)]
    [InlineData("Title\n===", 1)]
    public void Parse_Heading_KeepsItsLevel(string markdown, int level)
    {
        var node = Single(markdown);

        Assert.Equal(MarkdownNodeKind.Heading, node.Kind);
        Assert.Equal(level, node.HeadingLevel);
        Assert.Equal("Title", node.PlainText);
    }

    [Fact]
    public void Parse_Paragraphs_KeepTheirLineBreaks()
    {
        var nodes = MarkdownParser.Parse("one\ntwo\n\nthree").Nodes;

        Assert.Equal(["one\ntwo", "three"], nodes.Select(node => node.PlainText));
        Assert.All(nodes, node => Assert.Equal(MarkdownNodeKind.Paragraph, node.Kind));
    }

    [Fact]
    public void Parse_NestedLists_KeepNumbersAndDepth()
    {
        var list = Single("3. build\n   - api\n     - tests\n4. deploy");

        Assert.Equal(MarkdownNodeKind.List, list.Kind);
        Assert.Equal(["3.", "4."], list.Children.Select(item => item.Marker));
        var nested = list.Children[0].Children[1];
        Assert.Equal(MarkdownNodeKind.List, nested.Kind);
        Assert.Equal("◦", Assert.Single(nested.Children).Marker);
        Assert.Equal("tests", nested.Children[0].Children[1].Children[0].Children[0].PlainText);
    }

    [Fact]
    public void Parse_TaskList_ReportsCheckedState()
    {
        var list = Single("- [x] done\n- [ ] open\n- plain");

        Assert.Equal([true, false, null], list.Children.Select(item => item.IsChecked));
        Assert.Equal(["☑", "☐", "•"], list.Children.Select(item => item.Marker));
        Assert.Equal("done", list.Children[0].Children[0].PlainText);
    }

    [Fact]
    public void Parse_Quote_HoldsNestedBlocks()
    {
        var quote = Single("> note\n>\n> - item");

        Assert.Equal(MarkdownNodeKind.Quote, quote.Kind);
        Assert.Equal([MarkdownNodeKind.Paragraph, MarkdownNodeKind.List], quote.Children.Select(child => child.Kind));
    }

    [Fact]
    public void Parse_Rule_IsItsOwnBlock()
    {
        var nodes = MarkdownParser.Parse("above\n\n---\n\nbelow").Nodes;

        Assert.Equal(MarkdownNodeKind.Rule, nodes[1].Kind);
    }

    [Fact]
    public void Parse_Table_KeepsRowsAndAlignment()
    {
        var table = Single("| Name | Size |\n|:-----|-----:|\n| `a.cs` | 12 |");

        Assert.Equal(MarkdownNodeKind.Table, table.Kind);
        Assert.Equal(2, table.Children.Count);
        Assert.Equal(["Name", "Size"], table.Children[0].Children.Select(cell => cell.PlainText));
        Assert.Equal(["a.cs", "12"], table.Children[1].Children.Select(cell => cell.PlainText));
        Assert.Equal(MarkdownCellAlignment.Right, table.Children[1].Children[1].Alignment);
    }

    [Theory]
    [InlineData("| a | b |\n|---|---|\n| 1 |\n| 1 | 2 | 3 |")]
    [InlineData("| a | b |\n|---|---|\n|")]
    [InlineData("| a | b |\n|---|---|\n||||")]
    public void Parse_TableWithUnevenRows_FillsEveryRowToTheSameWidth(string markdown)
    {
        var table = MarkdownParser.Parse(markdown).Nodes[0];

        Assert.Equal(MarkdownNodeKind.Table, table.Kind);
        Assert.Single(table.Children.Select(row => row.Children.Count).Distinct());
    }

    [Theory]
    [InlineData("| a | b |\n| c | d |", "| c | d |")]
    [InlineData("| a | b\nplain", "plain")]
    [InlineData("|", "|")]
    public void Parse_BrokenTable_StaysReadable(string markdown, string expected)
    {
        var text = string.Concat(MarkdownParser.Parse(markdown).Nodes.SelectMany(Flatten).Select(node => node.PlainText));

        Assert.Contains(expected, text);
    }

    [Fact]
    public void Parse_Fence_KeepsCodeVerbatim()
    {
        var node = Single("```csharp\nvar a = **1**;\n\n  <b>\n```");

        Assert.Equal(MarkdownNodeKind.Code, node.Kind);
        Assert.Equal("csharp", node.Language);
        Assert.Equal("var a = **1**;\n\n  <b>", node.Code);
    }

    [Fact]
    public void Parse_UnclosedFence_IsAlreadyCode()
    {
        var nodes = MarkdownParser.Parse("before\n```py\nx = 1\n\n# comment").Nodes;

        Assert.Equal(2, nodes.Count);
        Assert.Equal(MarkdownNodeKind.Code, nodes[1].Kind);
        Assert.Equal("x = 1\n\n# comment", nodes[1].Code);
    }

    [Fact]
    public void Parse_InlineStyles_BecomeSpans()
    {
        var node = Single("**bold *both*** ~~old~~ `a * b` 2 * 3 * 4");

        Assert.Contains(new MarkdownSpan("bold ", MarkdownTextStyle.Bold), node.Spans);
        Assert.Contains(new MarkdownSpan("both", MarkdownTextStyle.Bold | MarkdownTextStyle.Italic), node.Spans);
        Assert.Contains(new MarkdownSpan("old", MarkdownTextStyle.Strikethrough), node.Spans);
        Assert.Contains(new MarkdownSpan("a * b", MarkdownTextStyle.Code), node.Spans);
        Assert.EndsWith("2 * 3 * 4", node.PlainText);
    }

    [Theory]
    [InlineData("[docs](https://example.com/a)", "docs", "https://example.com/a")]
    [InlineData("[docs](HTTP://example.com)", "docs", "http://example.com/")]
    [InlineData("<https://example.com/>", "https://example.com/", "https://example.com/")]
    [InlineData("https://example.com/x", "https://example.com/x", "https://example.com/x")]
    [InlineData("[docs][1]\n\n[1]: https://example.com/a", "docs", "https://example.com/a")]
    [InlineData("![chart](https://example.com/a.png)", "chart", "https://example.com/a.png")]
    [InlineData("![](https://example.com/a.png)", "https://example.com/a.png", "https://example.com/a.png")]
    [InlineData("[x](javascript:alert(1))", "x", null)]
    [InlineData("[x](file:///etc/passwd)", "x", null)]
    [InlineData("[x](ftp://example.com/a)", "x", null)]
    [InlineData("[x](custom-app://run)", "x", null)]
    [InlineData("[x](src/Program.cs)", "x", null)]
    [InlineData("[x](/etc/passwd)", "x", null)]
    [InlineData("[x](//example.com/a)", "x", null)]
    [InlineData("<someone@example.com>", "someone@example.com", null)]
    [InlineData("![x](data:image/png;base64,AAAA)", "x", null)]
    public void Parse_Link_IsActiveOnlyForHttpAndHttps(string markdown, string text, string? link)
    {
        var node = Single(markdown);

        Assert.Equal(text, node.PlainText);
        Assert.All(node.Spans, span => Assert.Equal(link, span.Link));
    }

    [Theory]
    [InlineData("<script>alert(1)</script>")]
    [InlineData("before <img src=\"https://example.com/a.png\"> after")]
    public void Parse_RawHtml_IsPlainText(string markdown)
    {
        Assert.Equal(markdown, Single(markdown).PlainText);
    }

    [Fact]
    public void Parse_LargeMessage_FinishesInReasonableTime()
    {
        var text = LargeMessage();
        var watch = Stopwatch.StartNew();

        var result = MarkdownParser.Parse(text);

        Assert.True(result.Nodes.Count > 1000);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(3), $"Parsing took {watch.Elapsed}");
    }

    internal static string LargeMessage()
    {
        var builder = new StringBuilder();
        for (var i = 0; builder.Length < 200 * 1024; i++)
        {
            builder.Append($"## Step {i}\n\nSome **bold** text with `code` and [a link](https://example.com/{i}).\n\n")
                .Append("- one\n  - nested\n- two\n\n| a | b |\n|---|---|\n| 1 | 2 |\n\n```cs\nvar x = 1;\n```\n\n");
        }

        return builder.ToString();
    }

    private static IEnumerable<MarkdownNode> Flatten(MarkdownNode node) =>
        node.Children.SelectMany(Flatten).Prepend(node);
}
