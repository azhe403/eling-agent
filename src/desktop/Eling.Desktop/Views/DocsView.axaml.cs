using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Eling.Desktop.ViewModels;

namespace Eling.Desktop.Views;

public partial class DocsView : UserControl
{
    private const double SideBySideWidth = 900;
    private const double ListWidth = 420;
    private const double TwoColumnWidth = 640;

    public DocsView()
    {
        InitializeComponent();
        Body.SizeChanged += (_, _) => Arrange();
        DocList.SizeChanged += (_, _) =>
        {
            if (DocList.ItemsPanelRoot is UniformGrid grid) grid.Columns = DocList.Bounds.Width >= TwoColumnWidth ? 2 : 1;
        };
        Reader.PropertyChanged += (_, e) =>
        {
            if (e.Property == IsVisibleProperty) Arrange();
        };
        Overlay.PointerPressed += (_, e) =>
        {
            if (ReferenceEquals(e.Source, Overlay)) Page?.CancelDelete();
        };
        Overlay.PropertyChanged += (_, e) =>
        {
            // The harmless button gets the focus, so that Escape and Enter leave without a change.
            if (e.Property == IsVisibleProperty && Overlay.IsVisible) Dispatcher.UIThread.Post(() => CancelDeleteButton.Focus(), DispatcherPriority.Loaded);
        };
        KeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape || Page is not { } page) return;
            // A draft is left alone: typed text must not be lost by a key.
            if (page.IsDeleteAsked) page.CancelDelete();
            else page.Close();
            e.Handled = true;
        };
    }

    private DocsViewModel? Page => DataContext as DocsViewModel;

    /// <summary>The reader stands beside the list when there is room, else in its place.</summary>
    private void Arrange()
    {
        var isOpen = Reader.IsVisible;
        var isBeside = isOpen && Body.Bounds.Width >= SideBySideWidth;
        ListPane.IsVisible = !isOpen || isBeside;
        Body.ColumnDefinitions[0].Width = isBeside ? new GridLength(ListWidth) : new GridLength(isOpen ? 0 : 1, GridUnitType.Star);
        Body.ColumnDefinitions[1].Width = new GridLength(isOpen ? 1 : 0, GridUnitType.Star);
    }

    private async void Copy_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string text }) return;
        try
        {
            if (TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard) throw new InvalidOperationException("There is no clipboard.");
            await clipboard.SetTextAsync(text);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.TraceWarning("Copying failed: {0}", ex.Message);
            Page?.Message.Error("Could not copy to the clipboard.");
        }
    }
}
