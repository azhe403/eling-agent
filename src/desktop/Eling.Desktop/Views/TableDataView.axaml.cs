using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Eling.Desktop.Models;
using Eling.Desktop.ViewModels;

namespace Eling.Desktop.Views;

/// <summary>The data card. Its handlers pass the clicked row or cell to the view model.</summary>
public partial class TableDataView : UserControl
{
    public TableDataView()
    {
        InitializeComponent();
    }

    private TableDataViewModel? ViewModel => DataContext as TableDataViewModel;

    private static T? ItemOf<T>(object? sender)
        where T : class => (sender as Control)?.DataContext as T;

    private void OnSortColumn(object? sender, RoutedEventArgs e)
    {
        if (ItemOf<GridColumn>(sender) is { } column) _ = ViewModel?.CycleSortAsync(column.Name);
    }

    private void OnRemoveCondition(object? sender, RoutedEventArgs e)
    {
        if (ItemOf<FilterRow>(sender) is { } row) ViewModel?.RemoveCondition(row);
    }

    private void OnRemoveSort(object? sender, RoutedEventArgs e)
    {
        if (ItemOf<SortRow>(sender) is { } row) ViewModel?.RemoveSort(row);
    }

    private void OnCellDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (ItemOf<GridCell>(sender) is { IsEditing: false } cell) ViewModel?.StartEdit(cell);
    }

    private void OnEditKeyDown(object? sender, KeyEventArgs e)
    {
        if (ItemOf<GridCell>(sender) is not { } cell) return;
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            _ = ViewModel?.CommitEditAsync(cell);
        }
        else if (e.Key == Key.Escape)
        {
            e.Handled = true;
            cell.IsEditing = false;
        }
    }

    private void OnCopyCell(object? sender, RoutedEventArgs e)
    {
        if (ItemOf<GridCell>(sender) is { } cell) _ = TopLevel.GetTopLevel(this)?.Clipboard?.SetTextAsync(cell.Text);
    }

    private void OnSetNull(object? sender, RoutedEventArgs e)
    {
        if (ItemOf<GridCell>(sender) is { } cell) _ = ViewModel?.SetNullAsync(cell);
    }

    private void OnSetEmpty(object? sender, RoutedEventArgs e)
    {
        if (ItemOf<GridCell>(sender) is { } cell) _ = ViewModel?.SetEmptyAsync(cell);
    }

    private void OnSetNow(object? sender, RoutedEventArgs e)
    {
        if (ItemOf<GridCell>(sender) is { } cell) _ = ViewModel?.SetNowAsync(cell);
    }

    private void OnDeleteRow(object? sender, RoutedEventArgs e)
    {
        if (ItemOf<GridRow>(sender) is { } row) ViewModel?.AskDelete(row);
    }
}
