using System.Globalization;
using Markdig.Extensions.Tables;
using Markdig.Extensions.TaskLists;
using Markdig.Syntax;

namespace Eling.Desktop.Formatting;

/// <summary>Turns Markdig blocks into the nodes the message view draws.</summary>
public static class MarkdownBlockConverter
{
    private static readonly string[] Bullets = ["•", "◦", "▪"];

    public static MarkdownNode Convert(Block block, int listDepth = 0) => block switch
    {
        HeadingBlock heading => new MarkdownNode
        {
            Kind = MarkdownNodeKind.Heading,
            HeadingLevel = heading.Level,
            Spans = MarkdownInlineConverter.Convert(heading.Inline)
        },
        CodeBlock code => new MarkdownNode
        {
            Kind = MarkdownNodeKind.Code,
            Code = code.Lines.ToString(),
            Language = (code as FencedCodeBlock)?.Info ?? string.Empty
        },
        ThematicBreakBlock => new MarkdownNode { Kind = MarkdownNodeKind.Rule },
        ListBlock list => new MarkdownNode
        {
            Kind = MarkdownNodeKind.List,
            Children = [.. list.OfType<ListItemBlock>().Select(item => ConvertItem(list, item, listDepth))]
        },
        QuoteBlock quote => new MarkdownNode
        {
            Kind = MarkdownNodeKind.Quote,
            Children = ConvertChildren(quote, listDepth)
        },
        Table table => ConvertTable(table),
        LeafBlock { Inline: not null } leaf => new MarkdownNode
        {
            Kind = MarkdownNodeKind.Paragraph,
            Spans = MarkdownInlineConverter.Convert(leaf.Inline)
        },
        LeafBlock leaf => MarkdownNode.PlainParagraph(leaf.Lines.ToString()),
        ContainerBlock container => new MarkdownNode
        {
            Kind = MarkdownNodeKind.Quote,
            Children = ConvertChildren(container, listDepth)
        },
        _ => MarkdownNode.PlainParagraph(string.Empty)
    };

    private static IReadOnlyList<MarkdownNode> ConvertChildren(ContainerBlock container, int listDepth) =>
        [.. container.Where(IsVisible).Select(child => Convert(child, listDepth))];

    public static bool IsVisible(Block block) =>
        block is not (LinkReferenceDefinitionGroup or LinkReferenceDefinition or BlankLineBlock);

    private static MarkdownNode ConvertItem(ListBlock list, ListItemBlock item, int listDepth)
    {
        var task = (item.FirstOrDefault() as ParagraphBlock)?.Inline?.FirstChild as TaskList;
        return new MarkdownNode
        {
            Kind = MarkdownNodeKind.ListItem,
            IsChecked = task?.Checked,
            Marker = MarkerOf(list, item, task, listDepth),
            Children = ConvertChildren(item, listDepth + 1)
        };
    }

    private static string MarkerOf(ListBlock list, ListItemBlock item, TaskList? task, int listDepth)
    {
        if (task is not null)
        {
            return task.Checked ? "☑" : "☐";
        }

        return list.IsOrdered
            ? item.Order.ToString(CultureInfo.InvariantCulture) + list.OrderedDelimiter
            : Bullets[Math.Min(listDepth, Bullets.Length - 1)];
    }

    private static MarkdownNode ConvertTable(Table table)
    {
        var rows = table.OfType<TableRow>().ToList();
        var columns = rows.Count == 0 ? 0 : rows.Max(row => row.Count);
        return new MarkdownNode
        {
            Kind = MarkdownNodeKind.Table,
            Children = [.. rows.Select(row => ConvertRow(table, row, columns))]
        };
    }

    /// <summary>Short rows are padded so every row fills the same columns.</summary>
    private static MarkdownNode ConvertRow(Table table, TableRow row, int columns) => new()
    {
        Kind = MarkdownNodeKind.TableRow,
        Children =
        [
            .. Enumerable.Range(0, columns).Select(column => new MarkdownNode
            {
                Kind = MarkdownNodeKind.TableCell,
                Alignment = AlignmentOf(table, column),
                Spans = column < row.Count && row[column] is TableCell cell ? CellSpans(cell) : []
            })
        ]
    };

    private static IReadOnlyList<MarkdownSpan> CellSpans(TableCell cell) =>
        [.. cell.OfType<LeafBlock>().SelectMany(leaf => MarkdownInlineConverter.Convert(leaf.Inline))];

    private static MarkdownCellAlignment AlignmentOf(Table table, int column)
    {
        var alignment = column < table.ColumnDefinitions.Count ? table.ColumnDefinitions[column].Alignment : null;
        return alignment switch
        {
            TableColumnAlign.Center => MarkdownCellAlignment.Center,
            TableColumnAlign.Right => MarkdownCellAlignment.Right,
            _ => MarkdownCellAlignment.Left
        };
    }
}
