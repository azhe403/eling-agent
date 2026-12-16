using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Eling.Desktop.Models;
using Eling.Desktop.ViewModels;

namespace Eling.Desktop.Views;

public partial class ShellJobsView : UserControl
{
    public ShellJobsView()
    {
        InitializeComponent();
        // The page is the visibility boundary: leaving it stops the retries,
        // opening it polls again at once.
        Loaded += (_, _) => (DataContext as ShellJobsViewModel)?.StartLiveRefresh();
        Unloaded += (_, _) => (DataContext as ShellJobsViewModel)?.StopLiveRefresh();
    }

    // Row actions act on the row in Tag and never touch the selection, so a
    // button click cannot open the job in the detail panel.
    private void OnRowStop(object? sender, RoutedEventArgs e) =>
        RunRowAction(sender, static (vm, row) => vm.StopRowAsync(row));

    private void OnRowStart(object? sender, RoutedEventArgs e) =>
        RunRowAction(sender, static (vm, row) => vm.RestartRowAsync(row));

    private void OnRowRestart(object? sender, RoutedEventArgs e) =>
        RunRowAction(sender, static (vm, row) => vm.RestartRowAsync(row));

    private void OnRowForget(object? sender, RoutedEventArgs e) =>
        RunRowAction(sender, static (vm, row) => vm.ForgetRowAsync(row));

    private void RunRowAction(object? sender, Func<ShellJobsViewModel, ShellJobRow, Task> action)
    {
        if ((sender as Control)?.Tag is ShellJobRow row && DataContext is ShellJobsViewModel vm)
        {
            _ = action(vm, row);
        }
    }

    /// <summary>Double-click on the splitter returns the list to its default width.</summary>
    private void OnSplitterDoubleTapped(object? sender, TappedEventArgs e) =>
        JobsSplitGrid.ColumnDefinitions[0].Width = new GridLength(420);
}
