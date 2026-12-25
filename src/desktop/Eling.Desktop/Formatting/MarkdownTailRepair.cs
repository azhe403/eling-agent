using Markdig.Extensions.Tables;
using Markdig.Syntax;

namespace Eling.Desktop.Formatting;

/// <summary>
/// A half-written last line often parses as something else for a moment: a list
/// dash as a heading underline, a table delimiter as prose. This finds those cases.
/// </summary>
public static class MarkdownTailRepair
{
    /// <summary>The text to parse instead, or null when the last line needs no help.</summary>
    public static string? Repair(string text, MarkdownDocument document)
    {
        var lastLineStart = text.AsSpan().LastIndexOfAny('\r', '\n') + 1;
        var line = text.AsSpan(lastLineStart).Trim().TrimStart("> ").ToString();
        if (lastLineStart == 0 || line.Length == 0)
        {
            return null;
        }

        return LastLeaf(document) switch
        {
            HeadingBlock { IsSetext: true } when line is "-" or "--" or "=" or "==" => text[..lastLineStart],
            FencedCodeBlock fence when IsPartialClosingFence(fence, line) => text[..lastLineStart],
            ParagraphBlock or Table or HeadingBlock { IsSetext: true } => CompleteTableDelimiter(text, lastLineStart, line),
            _ => null
        };
    }

    private static Block? LastLeaf(MarkdownDocument document)
    {
        Block? block = document.LastOrDefault(MarkdownBlockConverter.IsVisible);
        while (block is ContainerBlock { Count: > 0 } container and not Table)
        {
            block = container[^1];
        }

        return block;
    }

    private static bool IsPartialClosingFence(FencedCodeBlock fence, string line) =>
        fence.ClosingFencedCharCount == 0
        && line.Length < fence.OpeningFencedCharCount
        && line.All(character => character == fence.FencedChar);

    private static string? CompleteTableDelimiter(string text, int lastLineStart, string line)
    {
        if (line[0] != '|' || line.Any(character => character is not ('|' or '-' or ':' or ' ' or '\t')))
        {
            return null;
        }

        var lines = text[..lastLineStart].ReplaceLineEndings("\n").Split('\n');
        var header = lines[^2].Trim();
        var isFirstRow = lines.Length < 3 || !lines[^3].TrimStart().StartsWith('|');
        if (header.Length < 2 || header[0] != '|' || !isFirstRow)
        {
            return null;
        }

        var columns = CountColumns(header);
        var written = line.Trim('|').Split('|');
        if (written.Length > columns)
        {
            return null;
        }

        var cells = Enumerable.Range(0, columns)
            .Select(column => column < written.Length && IsDelimiterCell(written[column]) ? written[column].Trim() : "---");
        return $"{text[..lastLineStart]}|{string.Join('|', cells)}|";
    }

    private static bool IsDelimiterCell(string cell)
    {
        var dashes = cell.Trim().Trim(':');
        return dashes.Length > 0 && dashes.All(character => character == '-');
    }

    private static int CountColumns(string header)
    {
        var end = header.EndsWith('|') ? header.Length - 1 : header.Length;
        var columns = 1;
        for (var i = 1; i < end; i++)
        {
            if (header[i] == '|' && header[i - 1] != '\\')
            {
                columns++;
            }
        }

        return columns;
    }
}
