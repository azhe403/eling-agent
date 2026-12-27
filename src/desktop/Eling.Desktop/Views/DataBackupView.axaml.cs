using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Eling.Desktop.ViewModels;

namespace Eling.Desktop.Views;

public partial class DataBackupView : UserControl
{
    public DataBackupView() => InitializeComponent();

    private async void OnCopyMirror(object? sender, RoutedEventArgs e)
    {
        if (DataContext is DataBackupViewModel vm && TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard)
        {
            await clipboard.SetTextAsync(vm.MirrorDirectory);
        }
    }
}
