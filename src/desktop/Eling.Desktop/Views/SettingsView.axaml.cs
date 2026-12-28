using System;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Eling.Desktop.Models;
using Eling.Desktop.ViewModels;

namespace Eling.Desktop.Views;

public partial class SettingsView : UserControl
{
    /// <summary>Below this width the section list goes on top, or the fields get too narrow.</summary>
    private const double NarrowWidth = 520;

    private bool _isNarrow;

    public SettingsView()
    {
        AvaloniaXamlLoader.Load(this);
        // The shell loads the page when it opens; showing it does not load it twice.
        SizeChanged += (_, e) => Arrange(e.NewSize.Width < NarrowWidth);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == IsVisibleProperty || change.Property == DataContextProperty) ViewModel?.SetShown(IsVisible);
    }

    private SettingsViewModel? ViewModel => DataContext as SettingsViewModel;

    private void Arrange(bool isNarrow)
    {
        if (_isNarrow == isNarrow) return;
        _isNarrow = isNarrow;
        var sections = this.FindControl<WrapPanel>("SectionList")!;
        var content = this.FindControl<ScrollViewer>("SectionScroll")!;
        sections.Orientation = isNarrow ? Orientation.Horizontal : Orientation.Vertical;
        Grid.SetColumnSpan(sections, isNarrow ? 2 : 1);
        Grid.SetColumn(content, isNarrow ? 0 : 1);
        Grid.SetColumnSpan(content, isNarrow ? 2 : 1);
        Grid.SetRow(content, isNarrow ? 1 : 0);
        Grid.SetRowSpan(content, isNarrow ? 1 : 2);
    }

    private static InstanceRowViewModel? RowOf(object? sender) => (sender as Control)?.DataContext as InstanceRowViewModel;

    private async void OnTestInstance(object? sender, RoutedEventArgs e)
    {
        if (RowOf(sender) is { } row && ViewModel is { } vm) await vm.Instances.ShowTestAsync(row);
    }

    private async void OnTestToken(object? sender, RoutedEventArgs e)
    {
        if (RowOf(sender) is { } row && ViewModel is { } vm) await vm.Instances.TestTokenAsync(row);
    }

    private async void OnTestAdd(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is { } vm) await vm.TestAddInstanceAsync();
    }

    private void OnStartRename(object? sender, RoutedEventArgs e)
    {
        if (RowOf(sender) is not { } row) return;
        ViewModel?.Instances.StartRename(row);
        FocusIn(row, "RenameBox");
    }

    private void OnRenameKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key is not (Key.Enter or Key.Escape)) return;
        e.Handled = true;
        if (e.Key == Key.Enter) OnSaveRename(sender, e);
        else OnCancelRename(sender, e);
    }

    private void OnSaveRename(object? sender, RoutedEventArgs e)
    {
        if (RowOf(sender) is not { } row) return;
        ViewModel?.RenameInstance(row);
        FocusIn(row, row.IsRenaming ? "RenameBox" : "RenameButton");
    }

    private void OnCancelRename(object? sender, RoutedEventArgs e)
    {
        if (RowOf(sender) is not { } row) return;
        ViewModel?.Instances.CancelRename(row);
        FocusIn(row, "RenameButton");
    }

    private void OnAskRemove(object? sender, RoutedEventArgs e)
    {
        if (RowOf(sender) is { } row) ViewModel?.Instances.AskRemove(row);
    }

    private void OnCancelRemove(object? sender, RoutedEventArgs e)
    {
        if (RowOf(sender) is not { } row) return;
        ViewModel?.Instances.CancelRemove(row);
        FocusIn(row, "RemoveButton");
    }

    private void OnConfirmRemove(object? sender, RoutedEventArgs e)
    {
        if (RowOf(sender) is not { } row) return;
        ViewModel?.Instances.ConfirmRemove(row);
        this.FindControl<Button>("AddInstanceButton")?.Focus(NavigationMethod.Tab);
    }

    private void OnStartToken(object? sender, RoutedEventArgs e)
    {
        if (RowOf(sender) is not { } row) return;
        ViewModel?.Instances.StartTokenEdit(row);
        FocusIn(row, "TokenClientIdBox");
    }

    private void OnSaveToken(object? sender, RoutedEventArgs e)
    {
        if (RowOf(sender) is not { } row) return;
        ViewModel?.Instances.SaveAccessToken(row);
        FocusIn(row, row.IsEditingToken ? "TokenClientIdBox" : "TokenButton");
    }

    private void OnCancelToken(object? sender, RoutedEventArgs e)
    {
        if (RowOf(sender) is not { } row) return;
        ViewModel?.Instances.CancelTokenEdit(row);
        FocusIn(row, "TokenButton");
    }

    private void OnRemoveToken(object? sender, RoutedEventArgs e)
    {
        if (RowOf(sender) is not { } row) return;
        ViewModel?.Instances.RemoveAccessToken(row);
        FocusIn(row, "TokenButton");
    }

    /// <summary>The control that was used is gone from the row, so the focus goes to the one that follows it.</summary>
    private void FocusIn(InstanceRowViewModel row, string name) => Dispatcher.UIThread.Post(
        () =>
        {
            var target = this.FindControl<ItemsControl>("InstanceList")?.ContainerFromItem(row)?
                .GetVisualDescendants().OfType<Control>().FirstOrDefault(control => control.Name == name);
            target?.Focus(NavigationMethod.Tab);
            if (target is TextBox box) box.SelectAll();
        },
        DispatcherPriority.Loaded);
}
