using System.Diagnostics;
using Eling.Desktop.Formatting;

namespace Eling.Desktop.Tests;

/// <summary>
/// A streamed message is parsed again on every delta, so growing text must keep
/// finished blocks and still end up identical to parsing the whole text once.
/// </summary>
public class MarkdownStreamParserTests
{
    private const string Mixed =
        "Intro **bold**\nItems:\n- a\n  - b\n\n  more\n-c\n\n1. x\n1.y\n\n> quote\nlazy\n\n---\n\n| a | b |\n|:--|--:|\n| 1 | 2 |\n\n"
        + "text\n| c | d |\n|---|---|x\n\n```cs\nvar x = 1;\n\n# no\n```\n```a`\n\n    code\n\n    more\n\nTitle\n---\n#tag\n\n<b>hi</b>\n\n~~x~~ end";

    [Theory]
    [InlineData(Mixed)]
    [InlineData("See [a][1] and [b][2].\n\nMore text.\n\n[1]: https://example.com/a\n[2]: https://example.com/b\n\ntail [a][1]")]
    [InlineData("> - a\n>   ```\n>   x\n>   ```\n>\n> b\n\n- [ ] t\n- [x] u\n\n* * *\nend\n\n  - deep\n\n      code")]
    public void Update_EveryPrefix_MatchesParsingItAtOnce(string text)
    {
        foreach (var source in new[] { text, text.Replace("\n", "\r\n") })
        {
            var parser = new MarkdownStreamParser();
            for (var length = 1; length <= source.Length; length++)
            {
                var streamed = parser.Update(source[..length]);
                var whole = MarkdownParser.Parse(source[..length]).Nodes;

                Assert.True(
                    streamed.Count == whole.Count && streamed.Zip(whole).All(pair => pair.First.ContentEquals(pair.Second)),
                    $"Streaming differs from a full parse after {length} characters: {source[..length]}");
            }
        }
    }

    [Fact]
    public void Update_GrowingText_ReusesFinishedBlocks()
    {
        var parser = new MarkdownStreamParser();
        var before = parser.Update("# Title\n\nFirst.\n\n- a\n- b\n\nTail gr");

        var after = parser.Update("# Title\n\nFirst.\n\n- a\n- b\n\nTail grows\n\nand more");

        Assert.Same(before[0], after[0]);
        Assert.Same(before[1], after[1]);
        Assert.Same(before[2], after[2]);
        Assert.NotSame(before[3], after[3]);
        Assert.Equal("Tail grows", after[3].PlainText);
        Assert.Equal(5, after.Count);
    }

    [Fact]
    public void Update_ReplacedText_DropsTheOldBlocks()
    {
        var parser = new MarkdownStreamParser();
        parser.Update("one\n\ntwo\n\nthree");

        Assert.Equal("other", Assert.Single(parser.Update("other")).PlainText);
        Assert.Empty(parser.Update(null));
    }

    [Fact]
    public void Update_LateLinkDefinition_ResolvesEarlierText()
    {
        var parser = new MarkdownStreamParser();
        parser.Update("See [docs][1].\n\nMiddle.\n\nEnd.\n\n");

        var nodes = parser.Update("See [docs][1].\n\nMiddle.\n\nEnd.\n\n[1]: https://example.com/a");

        Assert.Contains(nodes[0].Spans, span => span.Link == "https://example.com/a");
    }

    [Fact]
    public void Update_FenceWhileTyping_StaysOneCodeBlock()
    {
        const string text = "```cs\nvar x = 1;\nvar y = 2;\n```";
        var parser = new MarkdownStreamParser();
        for (var length = 3; length <= text.Length; length++)
        {
            var node = Assert.Single(parser.Update(text[..length]));

            Assert.Equal(MarkdownNodeKind.Code, node.Kind);
            Assert.DoesNotContain('`', node.Code);
        }
    }

    [Fact]
    public void Update_TableWhileTyping_NeverFallsBackToText()
    {
        const string head = "| Name | Size |\n|";
        const string text = head + ":---|---:|\n| a | 1 |\n| b | `x|y` |\n";
        var parser = new MarkdownStreamParser();
        for (var length = head.Length; length <= text.Length; length++)
        {
            var node = Assert.Single(parser.Update(text[..length]));

            Assert.Equal(MarkdownNodeKind.Table, node.Kind);
            Assert.Equal(["Name", "Size"], node.Children[0].Children.Take(2).Select(cell => cell.PlainText));
        }
    }

    [Fact]
    public void Update_ListAfterProse_NeverFlashesAsAHeading()
    {
        const string text = "Items:\n- one";
        var parser = new MarkdownStreamParser();
        for (var length = 1; length <= text.Length; length++)
        {
            Assert.DoesNotContain(parser.Update(text[..length]), node => node.Kind == MarkdownNodeKind.Heading);
        }
    }

    [Fact]
    public void Update_TooDeeplyNested_ShowsTheTextInstead()
    {
        var text = new string('>', 5000) + " deep";

        var node = Assert.Single(new MarkdownStreamParser().Update(text));

        Assert.Equal(text, node.PlainText);
    }

    [Fact]
    public void Update_LargeMessage_AppendsWithoutParsingItAllAgain()
    {
        var text = MarkdownParserTests.LargeMessage();
        var parser = new MarkdownStreamParser();
        var before = parser.Update(text);
        var watch = Stopwatch.StartNew();

        for (var i = 0; i < 100; i++)
        {
            text += "word ";
            parser.Update(text);
        }

        Assert.Same(before[0], parser.Update(text)[0]);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(3), $"100 appends took {watch.Elapsed}");
    }
}
