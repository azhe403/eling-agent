using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Eling.Desktop.ViewModels;

namespace Eling.Desktop.Views;

public partial class CommitLeaseView : UserControl
{
    public CommitLeaseView()
    {
        InitializeComponent();
        Overlay.PointerPressed += (_, e) =>
        {
            if (ReferenceEquals(e.Source, Overlay)) Close();
        };
        Overlay.PropertyChanged += OnOverlayChanged;
        KeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape || !Overlay.IsVisible) return;
            e.Handled = true;
            Close();
        };
    }

    private void Close() => (DataContext as CommitLeaseViewModel)?.Close();

    /// <summary>The harmless button gets the focus, so that Escape and Enter leave without a change.</summary>
    private void OnOverlayChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property != IsVisibleProperty || !Overlay.IsVisible) return;
        Dispatcher.UIThread.Post(() => (CancelButton.IsVisible ? CancelButton : CloseButton).Focus(), DispatcherPriority.Loaded);
    }
}
