using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Eling.Desktop.Models;
using Eling.Desktop.ViewModels;

namespace Eling.Desktop.Views;

public partial class ElasticsearchView : UserControl
{
    public ElasticsearchView()
    {
        InitializeComponent();
    }

    private ElasticsearchViewModel? Page => DataContext as ElasticsearchViewModel;

    private async void OnRefreshIndices(object? sender, RoutedEventArgs e)
    {
        if (Page is { } page) await page.LoadIndicesAsync();
    }

    private async void OnIndexClicked(object? sender, RoutedEventArgs e)
    {
        if (Page is { } page && sender is Control { DataContext: EsIndexRow row }) await page.OpenRowAsync(row);
    }

    private async void OnGroupToggleClicked(object? sender, RoutedEventArgs e)
    {
        if (Page is { } page && sender is Control { DataContext: EsIndexRow { IsGroup: true } row }) await page.ToggleGroupAsync(row);
    }

    private void OnClearIndexQuery(object? sender, RoutedEventArgs e) => Page?.ClearIndexQuery();

    private void OnViewClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { Tag: string view }) Page?.ShowView(view);
    }

    private async void OnFilterMode(object? sender, RoutedEventArgs e)
    {
        if (Page is { } page) await page.SetFilterModeAsync(true);
    }

    private async void OnLuceneMode(object? sender, RoutedEventArgs e)
    {
        if (Page is { } page) await page.SetFilterModeAsync(false);
    }

    private async void OnAnd(object? sender, RoutedEventArgs e)
    {
        if (Page is { } page) await page.SetLogicAsync(false);
    }

    private async void OnOr(object? sender, RoutedEventArgs e)
    {
        if (Page is { } page) await page.SetLogicAsync(true);
    }

    private void OnAddFilter(object? sender, RoutedEventArgs e) => Page?.AddFilter();

    private async void OnRemoveFilter(object? sender, RoutedEventArgs e)
    {
        if (Page is { } page && sender is Control { DataContext: EsFilterRow row }) await page.RemoveFilterAsync(row);
    }

    private async void OnSearchKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && Page is { } page) await page.RefreshAsync();
    }

    private async void OnRefresh(object? sender, RoutedEventArgs e)
    {
        if (Page is { } page) await page.ClearZoomAsync();
    }

    private async void OnClearZoom(object? sender, RoutedEventArgs e)
    {
        if (Page is { } page) await page.ClearZoomAsync();
    }

    private async void OnBucketClicked(object? sender, RoutedEventArgs e)
    {
        if (Page is { } page && sender is Control { DataContext: EsBucketBar bar }) await page.ZoomAsync(bar);
    }

    private async void OnPrevious(object? sender, RoutedEventArgs e)
    {
        if (Page is { } page) await page.GoToPageAsync(-1);
    }

    private async void OnNext(object? sender, RoutedEventArgs e)
    {
        if (Page is { } page) await page.GoToPageAsync(1);
    }

    private void OnDocumentClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: EsDocumentRow row }) Page?.ToggleDocument(row);
    }

    private async void OnRunSearch(object? sender, RoutedEventArgs e)
    {
        if (Page is { } page) await page.RunSearchAsync();
    }

    private async void OnRunCount(object? sender, RoutedEventArgs e)
    {
        if (Page is { } page) await page.RunCountAsync();
    }
}
