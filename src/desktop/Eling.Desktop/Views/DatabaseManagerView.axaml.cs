using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Eling.Desktop.Models;
using Eling.Desktop.ViewModels;

namespace Eling.Desktop.Views;

/// <summary>The connection dialogs. A click outside does not close them, so typed text is not lost.</summary>
public partial class DatabaseManagerView : UserControl
{
    public DatabaseManagerView()
    {
        InitializeComponent();
        Overlay.PropertyChanged += OnOverlayChanged;
        KeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape || !Overlay.IsVisible) return;
            e.Handled = true;
            (DataContext as DatabaseManagerViewModel)?.Close();
        };
    }

    /// <summary>The harmless button gets the focus, so that Escape and Enter leave without a change.</summary>
    private void OnAddDataView(object? sender, RoutedEventArgs e) => (DataContext as DatabaseManagerViewModel)?.Form?.AddDataView();

    private void OnRemoveDataView(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: DataViewFormRow row }) (DataContext as DatabaseManagerViewModel)?.Form?.RemoveDataView(row);
    }

    private void OnOverlayChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property != IsVisibleProperty || !Overlay.IsVisible) return;
        Dispatcher.UIThread.Post(
            () => (FormCancel.IsEffectivelyVisible ? FormCancel : DeleteCancel.IsEffectivelyVisible ? DeleteCancel : ImportCancel).Focus(),
            DispatcherPriority.Loaded);
    }
}
