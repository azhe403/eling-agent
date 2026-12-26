using System;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Eling.Desktop.Models;
using Eling.Desktop.ViewModels;
using Serilog;

namespace Eling.Desktop.Views;

/// <summary>
/// The provider list. Moving a row rebuilds its controls, so this view gives the keyboard
/// focus back afterwards, and drags by marking the target instead of moving rows live.
/// </summary>
public partial class ChatProvidersView : UserControl
{
    private ChatProvidersViewModel? _viewModel;
    private ChatProviderRowViewModel? _dragged;
    private int _dropIndex = -1;

    public ChatProvidersView()
    {
        AvaloniaXamlLoader.Load(this);
        DataContextChanged += (_, _) => Bind(DataContext as ChatProvidersViewModel);
        AddHandler(KeyDownEvent, OnDragKeyDown, RoutingStrategies.Tunnel);
    }

    private ItemsControl ListControl => this.FindControl<ItemsControl>("RowList")!;

    private void Bind(ChatProvidersViewModel? viewModel)
    {
        EndDrag();
        if (_viewModel is not null) _viewModel.FocusRequested -= OnFocusRequested;
        _viewModel = viewModel;
        if (_viewModel is not null) _viewModel.FocusRequested += OnFocusRequested;
    }

    private async void OnMoveUp(object? sender, RoutedEventArgs e)
    {
        if (RowOf(sender) is { } row && _viewModel is { } list) await list.MoveUpAsync(row);
    }

    private async void OnMoveDown(object? sender, RoutedEventArgs e)
    {
        if (RowOf(sender) is { } row && _viewModel is { } list) await list.MoveDownAsync(row);
    }

    private async void OnCopyCommand(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.DataContext is not SetupCommand command) return;
        try
        {
            if (TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard) throw new InvalidOperationException("There is no clipboard.");
            await clipboard.SetTextAsync(command.Text);
            command.ShowCopied(isCopied: true);
        }
        catch (Exception ex)
        {
            Log.ForContext<ChatProvidersView>().Warning(ex, "Copying a command failed");
            command.ShowCopied(isCopied: false);
        }
    }

    private void OnKeep(object? sender, RoutedEventArgs e)
    {
        if (RowOf(sender) is not { } row) return;
        row.CancelRemove();
        Find(row, "RemoveButton")?.Focus(NavigationMethod.Tab);
    }

    private static ChatProviderRowViewModel? RowOf(object? sender) => (sender as Control)?.DataContext as ChatProviderRowViewModel;

    private void OnFocusRequested(ChatProviderRowViewModel? row, ProviderControl control) =>
        // After layout: the controls of a moved row do not exist yet.
        Dispatcher.UIThread.Post(() => FocusControl(row, control), DispatcherPriority.Loaded);

    private void FocusControl(ChatProviderRowViewModel? row, ProviderControl control)
    {
        if (!IsEffectivelyVisible) return;
        var focused = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() as Control;
        // The user went on to something else while a save ran.
        if (focused is not null && focused.IsEffectivelyVisible && focused.FindAncestorOfType<ChatProvidersView>(includeSelf: true) is null
            && focused is TextBox) return;

        var target = row is null ? this.FindControl<Button>("AddButton") : control switch
        {
            ProviderControl.MoveUp => Enabled(Find(row, "MoveUpButton")) ?? Find(row, "MoveDownButton"),
            ProviderControl.MoveDown => Enabled(Find(row, "MoveDownButton")) ?? Find(row, "MoveUpButton"),
            ProviderControl.Name => Find(row, "NameBox"),
            ProviderControl.Save => Find(row, "SaveButton"),
            _ => Find(row, "EditButton")
        };
        target?.Focus(NavigationMethod.Tab);
        if (target is TextBox name) name.SelectAll();
        target?.BringIntoView();
    }

    private static Control? Enabled(Control? control) => control?.IsEnabled == true ? control : null;

    private Control? Find(ChatProviderRowViewModel row, string name)
    {
        Visual? container = row.IsDraft ? this.FindControl<ContentControl>("DraftHost") : ListControl.ContainerFromItem(row);
        return container?.GetVisualDescendants().OfType<Control>().FirstOrDefault(control => control.Name == name);
    }

    private void OnDragPressed(object? sender, PointerPressedEventArgs e)
    {
        if (RowOf(sender) is not { } row || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        _dragged = row;
        e.Pointer.Capture(ListControl);
        ListControl.PointerMoved += OnDragMoved;
        ListControl.PointerReleased += OnDragReleased;
        ListControl.PointerCaptureLost += OnDragLost;
        e.Handled = true;
    }

    private void OnDragMoved(object? sender, PointerEventArgs e)
    {
        if (_dragged is null || _viewModel is not { } list) return;
        var y = e.GetPosition(ListControl).Y;
        var gap = 0;
        for (; gap < list.Rows.Count; gap++)
        {
            if (ListControl.ContainerFromIndex(gap) is not { } container) break;
            var top = container.TranslatePoint(default, ListControl)?.Y ?? 0;
            if (y < top + container.Bounds.Height / 2) break;
        }

        // Gaps are counted with the dragged row still in the list.
        var from = list.Rows.IndexOf(_dragged);
        _dropIndex = gap > from ? gap - 1 : gap;
        var isMove = _dropIndex != from;
        for (var i = 0; i < list.Rows.Count; i++)
        {
            list.Rows[i].IsDropBefore = isMove && i == gap;
            list.Rows[i].IsDropAfter = isMove && gap == list.Rows.Count && i == gap - 1;
        }

        ListControl.ContainerFromIndex(Math.Min(gap, list.Rows.Count - 1))?.BringIntoView();
    }

    private async void OnDragReleased(object? sender, PointerReleasedEventArgs e)
    {
        var row = _dragged;
        var index = _dropIndex;
        EndDrag();
        e.Pointer.Capture(null);
        if (row is not null && index >= 0 && _viewModel is { } list) await list.MoveToAsync(row, index);
    }

    private void OnDragLost(object? sender, PointerCaptureLostEventArgs e) => EndDrag();

    private void OnDragKeyDown(object? sender, KeyEventArgs e)
    {
        if (_dragged is null || e.Key != Key.Escape) return;
        EndDrag();
        e.Handled = true;
    }

    private void EndDrag()
    {
        _dragged = null;
        _dropIndex = -1;
        ListControl.PointerMoved -= OnDragMoved;
        ListControl.PointerReleased -= OnDragReleased;
        ListControl.PointerCaptureLost -= OnDragLost;
        if (_viewModel is null) return;
        foreach (var row in _viewModel.Rows)
        {
            row.IsDropBefore = false;
            row.IsDropAfter = false;
        }
    }
}
