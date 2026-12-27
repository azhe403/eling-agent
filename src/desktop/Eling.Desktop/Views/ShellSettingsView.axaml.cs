using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Eling.Desktop.ViewModels;

namespace Eling.Desktop.Views;

public partial class ShellSettingsView : UserControl
{
    public ShellSettingsView()
    {
        InitializeComponent();
        FolderPicker.Closed += path => _ = Page?.OnBrowseClosedAsync(path);
    }

    private ShellSettingsViewModel? Page => DataContext as ShellSettingsViewModel;

    private void OnLimitLeft(object? sender, RoutedEventArgs e) => _ = Page?.SaveLimitsAsync();

    private void OnLimitKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        _ = Page?.SaveLimitsAsync();
    }

    private void OnDirectoryKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        _ = Page?.AddDirectory();
    }

    private void OnCommandKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        _ = Page?.AddCommand();
    }
}
