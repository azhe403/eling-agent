using System;
using System.ComponentModel;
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
/// The provider list and the form of the selected provider. Moving a row rebuilds its controls, so
/// this view gives the keyboard focus back, and drags by marking the target instead of moving rows live.
/// </summary>
public partial class ChatProvidersView : UserControl
{
    private ChatProvidersViewModel? _viewModel;
    private ChatProviderRowViewModel? _dragged;
    private int _dropIndex = -1;
    private bool _isNarrow;

    /// <summary>Below this the form would be too narrow beside the list.</summary>
    private const double NarrowWidth = 560;
    private const double MinBoxHeight = 360;

    public ChatProvidersView()
    {
        AvaloniaXamlLoader.Load(this);
        DataContextChanged += (_, _) => Bind(DataContext as ChatProvidersViewModel);
        AddHandler(KeyDownEvent, OnDragKeyDown, RoutingStrategies.Tunnel);
        SizeChanged += (_, e) => Arrange(e.NewSize.Width < NarrowWidth);
        LayoutUpdated += (_, _) => FitBox();
    }

    /// <summary>
    /// Gives the list and the form the height that the rest of the page leaves, so that each scrolls
    /// on its own. Below each other they are one long page.
    /// </summary>
    private void FitBox()
    {
        var box = this.FindControl<Border>("ProviderBox")!;
        var height = double.PositiveInfinity;
        if (!_isNarrow)
        {
            if (!IsEffectivelyVisible || this.FindAncestorOfType<ScrollViewer>() is not { Content: Control page } scroll) return;
            var others = page.DesiredSize.Height - box.DesiredSize.Height + box.Margin.Top + box.Margin.Bottom;
            height = Math.Max(MinBoxHeight, Math.Floor(scroll.Viewport.Height - others));
        }

        if (box.MaxHeight != height) box.MaxHeight = height;
    }

    private void Arrange(bool isNarrow)
    {
        if (_isNarrow == isNarrow) return;
        _isNarrow = isNarrow;
        var list = this.FindControl<ScrollViewer>("ProviderList")!;
        var detail = this.FindControl<Border>("ProviderDetail")!;
        Grid.SetColumnSpan(list, isNarrow ? 2 : 1);
        Grid.SetColumn(detail, isNarrow ? 0 : 1);
        Grid.SetColumnSpan(detail, isNarrow ? 2 : 1);
        Grid.SetRow(detail, isNarrow ? 1 : 0);
    }

    /// <summary>The controls of the form are used again for the next provider, so only the selection tells about it.</summary>
    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        // After layout: only then the models have a place in the list.
        if (e.PropertyName == nameof(ChatProvidersViewModel.Selected)) Dispatcher.UIThread.Post(ScrollToChosen, DispatcherPriority.Background);
    }

    private void OnSelect(object? sender, RoutedEventArgs e)
    {
        if (RowOf(sender) is { } row) _viewModel?.Select(row);
    }

    /// <summary>The chosen model can be far down the list.</summary>
    private void ScrollToChosen()
    {
        if (FindIn(this.FindControl<ContentControl>("DetailHost"), "ModelScroll") is not ScrollViewer { Content: ItemsControl models } scroll
            || RowOf(models) is not { } row) return;
        if (scroll.FindAncestorOfType<ScrollViewer>() is { } form) form.Offset = default;
        scroll.Offset = default;
        var chosen = row.Models.FirstOrDefault(model => model.IsSelected);
        if (chosen is null || models.ContainerFromItem(chosen) is not { } container) return;
        if (container.Bounds.Bottom > scroll.Viewport.Height) scroll.Offset = new Vector(0, container.Bounds.Top - (scroll.Viewport.Height / 2));
    }

    private ItemsControl ListControl => this.FindControl<ItemsControl>("RowList")!;

    private void Bind(ChatProvidersViewModel? viewModel)
    {
        EndDrag();
        if (_viewModel is not null)
        {
            _viewModel.FocusRequested -= OnFocusRequested;
            _viewModel.PropertyChanged -= OnViewModelChanged;
        }

        _viewModel = viewModel;
        if (_viewModel is null) return;
        _viewModel.FocusRequested += OnFocusRequested;
        _viewModel.PropertyChanged += OnViewModelChanged;
        Dispatcher.UIThread.Post(ScrollToChosen, DispatcherPriority.Background);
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

    /// <summary>A size is taken when its box is left, or with Enter.</summary>
    private void OnSizeKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || sender is not TextBox { DataContext: ProviderModelViewModel model } box) return;
        model.SizeText = box.Text ?? "";
        e.Handled = true;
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
            _ => FindItem(row)
        };
        target?.Focus(NavigationMethod.Tab);
        if (target is TextBox name) name.SelectAll();
        target?.BringIntoView();
    }

    private static Control? Enabled(Control? control) => control?.IsEnabled == true ? control : null;

    /// <summary>A control of the form, when it shows this provider.</summary>
    private Control? Find(ChatProviderRowViewModel row, string name) =>
        _viewModel?.Selected == row ? FindIn(this.FindControl<ContentControl>("DetailHost"), name) : FindItem(row);

    private Control? FindItem(ChatProviderRowViewModel row) =>
        FindIn(row.IsDraft ? this.FindControl<ContentControl>("DraftHost") : ListControl.ContainerFromItem(row), "SelectButton");

    private static Control? FindIn(Visual? container, string name) =>
        container?.GetVisualDescendants().OfType<Control>().FirstOrDefault(control => control.Name == name);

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
