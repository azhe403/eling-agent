using Markdig;
using Markdig.Extensions.EmphasisExtras;
using Markdig.Syntax;

namespace Eling.Desktop.Formatting;

/// <summary>Parses markdown text into view nodes. Raw HTML stays literal text.</summary>
public static class MarkdownParser
{
    private static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder()
        .UsePipeTables()
        .UseTaskLists()
        .UseEmphasisExtras(EmphasisExtraOptions.Strikethrough)
        .UseAutoLinks()
        .DisableHtml()
        .Build();

    public static MarkdownParseResult Parse(string text)
    {
        var document = Markdown.Parse(text, Pipeline);
        if (MarkdownTailRepair.Repair(text, document) is { } repaired)
        {
            document = Markdown.Parse(repaired, Pipeline);
        }

        var blocks = document.Where(MarkdownBlockConverter.IsVisible).ToList();
        var nodes = blocks.Select(block => MarkdownBlockConverter.Convert(block)).ToList();
        var hasDefinitions = document.Descendants<LinkReferenceDefinition>().Any();
        var lineStarts = LineStarts(text);

        // Only a block after a blank line, and begun on a finished line, can no
        // longer be merged into the one before it by text that arrives later.
        for (var index = blocks.Count - 1; index > 0; index--)
        {
            var line = blocks[index].Line;
            if (line > 0
                && line < lineStarts.Count - 1
                && text.AsSpan(lineStarts[line - 1], lineStarts[line] - lineStarts[line - 1]).IsWhiteSpace())
            {
                return new MarkdownParseResult(nodes, hasDefinitions, lineStarts[line], index);
            }
        }

        return new MarkdownParseResult(nodes, hasDefinitions, RestartOffset: 0, RestartIndex: 0);
    }

    private static List<int> LineStarts(string text)
    {
        var starts = new List<int> { 0 };
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '\n' || (text[i] == '\r' && (i + 1 == text.Length || text[i + 1] != '\n')))
            {
                starts.Add(i + 1);
            }
        }

        return starts;
    }
}
