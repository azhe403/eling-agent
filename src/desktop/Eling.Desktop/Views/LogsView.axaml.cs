using System;
using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using Eling.Desktop.ViewModels;

namespace Eling.Desktop.Views;

public partial class LogsView : UserControl
{
    private LogsViewModel? _viewModel;

    public LogsView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        LogList.AddHandler(ScrollViewer.ScrollChangedEvent, OnScrollChanged);
    }

    private void InitializeComponent() => AvaloniaXamlLoader.Load(this);

    /// <summary>
    /// The page follows whichever instance is active, so the scroll subscription
    /// moves with the data context instead of pinning the first one.
    /// </summary>
    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        if (_viewModel is not null)
        {
            _viewModel.ScrollToEndRequested -= OnScrollToEndRequested;
        }

        _viewModel = DataContext as LogsViewModel;
        if (_viewModel is not null)
        {
            _viewModel.ScrollToEndRequested += OnScrollToEndRequested;
        }
    }

    private void OnScrollToEndRequested()
    {
        if (_viewModel is null || _viewModel.LogLines.Count == 0)
        {
            return;
        }

        LogList.ScrollIntoView(_viewModel.LogLines[^1]);
    }

    /// <summary>Feeds the reader's position back so the "new lines" chip only counts while scrolled up.</summary>
    private void OnScrollChanged(object? sender, ScrollChangedEventArgs e)
    {
        if (_viewModel is null || e.Source is not ScrollViewer viewer)
        {
            return;
        }

        _viewModel.AtBottom = viewer.Offset.Y + viewer.Viewport.Height >= viewer.Extent.Height - 24;
    }

    /// <summary>Picking another file re-reads it, like the dashboard's date picker.</summary>
    private void OnFileSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_viewModel is null || FileList.SelectedItem is null)
        {
            return;
        }

        _ = _viewModel.ApplyFiltersAsync();
    }

    private void OnFilterSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_viewModel is null)
        {
            return;
        }

        _ = _viewModel.ApplyFiltersAsync();
    }
}
