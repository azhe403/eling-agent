using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using Eling.Desktop.Models;
using Eling.Desktop.ViewModels;

namespace Eling.Desktop.Views;

public partial class AuditTrailView : UserControl
{
    public AuditTrailView()
    {
        AvaloniaXamlLoader.Load(this);
        Watch(this.FindControl<AutoCompleteBox>("ActorBox")!);
        Watch(this.FindControl<AutoCompleteBox>("ActionBox")!);
        foreach (var name in new[] { "FromPicker", "ToPicker" })
        {
            // Posted: the picker writes its date to the view model after the event.
            this.FindControl<CalendarDatePicker>(name)!.SelectedDateChanged += (_, _) =>
                Dispatcher.UIThread.Post(() => _ = ViewModel?.CommitFiltersAsync());
        }
        var overlay = this.FindControl<Border>("Overlay")!;
        overlay.PointerPressed += (_, e) =>
        {
            if (ReferenceEquals(e.Source, overlay)) ViewModel?.Close();
        };
        overlay.PropertyChanged += (_, e) =>
        {
            if (e.Property == IsVisibleProperty && overlay.IsVisible)
            {
                Dispatcher.UIThread.Post(() => this.FindControl<Button>("CloseButton")?.Focus(), DispatcherPriority.Loaded);
            }
        };
        KeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape || !overlay.IsVisible) return;
            e.Handled = true;
            ViewModel?.Close();
        };
    }

    private AuditTrailViewModel? ViewModel => DataContext as AuditTrailViewModel;

    /// <summary>A name filter applies on a pick, Enter or leaving the field, and at once when cleared.</summary>
    private void Watch(AutoCompleteBox box)
    {
        box.GotFocus += async (_, _) =>
        {
            if (ViewModel is not { } vm || box.IsDropDownOpen) return;
            await vm.LoadFiltersAsync();
            if (box.IsKeyboardFocusWithin) box.IsDropDownOpen = true;
        };
        box.LostFocus += (_, _) =>
        {
            if (!box.IsKeyboardFocusWithin && !box.IsDropDownOpen) Commit();
        };
        box.DropDownClosed += (_, _) => Commit();
        box.TextChanged += (_, _) =>
        {
            if (string.IsNullOrEmpty(box.Text)) Commit();
        };
        box.KeyUp += (_, e) =>
        {
            if (e.Key == Key.Enter) Commit();
        };

        // Posted: the box writes its text to the view model after the event.
        void Commit() => Dispatcher.UIThread.Post(() => _ = ViewModel?.CommitFiltersAsync());
    }

    private void OnRowTapped(object? sender, TappedEventArgs e)
    {
        if ((sender as Control)?.DataContext is AuditRow row) ViewModel?.Open(row);
    }
}
