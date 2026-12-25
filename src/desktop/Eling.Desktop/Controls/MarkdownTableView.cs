using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Eling.Desktop.Formatting;

namespace Eling.Desktop.Controls;

/// <summary>A table that scrolls sideways when it is wider than the message.</summary>
public sealed class MarkdownTableView : Border, IMarkdownBlockView
{
    private const double MaxCellWidth = 360;

    private readonly Grid _grid = new();
    private int _columns;

    public MarkdownTableView()
    {
        BorderBrush = MarkdownTheme.Border;
        BorderThickness = new Thickness(1, 1, 0, 0);
        HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left;
        Child = new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = _grid
        };
    }

    public bool TryUpdate(MarkdownNode node)
    {
        if (node.Kind != MarkdownNodeKind.Table)
        {
            return false;
        }

        var columns = node.Children.Count == 0 ? 0 : node.Children[0].Children.Count;
        if (columns != _columns)
        {
            Reset(columns);
        }

        while (_grid.RowDefinitions.Count < node.Children.Count)
        {
            _grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        }

        var cells = node.Children.SelectMany(row => row.Children).ToList();
        for (var i = 0; i < cells.Count; i++)
        {
            CellAt(i).TryUpdate(cells[i]);
        }

        if (_grid.Children.Count > cells.Count)
        {
            _grid.Children.RemoveRange(cells.Count, _grid.Children.Count - cells.Count);
            _grid.RowDefinitions.RemoveRange(node.Children.Count, _grid.RowDefinitions.Count - node.Children.Count);
        }

        return true;
    }

    private void Reset(int columns)
    {
        _grid.Children.Clear();
        _grid.RowDefinitions.Clear();
        _grid.ColumnDefinitions.Clear();
        for (var i = 0; i < columns; i++)
        {
            _grid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
        }

        _columns = columns;
    }

    private MarkdownTextBlock CellAt(int index)
    {
        if (index < _grid.Children.Count)
        {
            return (MarkdownTextBlock)((Border)_grid.Children[index]).Child!;
        }

        var isHeader = index < _columns;
        var text = new MarkdownTextBlock(MarkdownNodeKind.TableCell, isHeader) { MaxWidth = MaxCellWidth };
        var cell = new Border
        {
            BorderBrush = MarkdownTheme.Border,
            BorderThickness = new Thickness(0, 0, 1, 1),
            Background = isHeader ? MarkdownTheme.Separator : null,
            Padding = new Thickness(8, 4),
            Child = text
        };
        Grid.SetRow(cell, index / _columns);
        Grid.SetColumn(cell, index % _columns);
        _grid.Children.Add(cell);
        return text;
    }
}
