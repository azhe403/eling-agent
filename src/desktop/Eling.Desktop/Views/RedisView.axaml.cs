using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Eling.Desktop.Models;
using Eling.Desktop.ViewModels;

namespace Eling.Desktop.Views;

public partial class RedisView : UserControl
{
    private readonly DispatcherTimer _tickTimer = new() { Interval = TimeSpan.FromSeconds(1) };

    public RedisView()
    {
        InitializeComponent();
        _tickTimer.Tick += OnTick;
        KeyQuestion.PropertyChanged += (_, e) => FocusOnOpen(e, CancelKey);
        PrefixQuestion.PropertyChanged += (_, e) => FocusOnOpen(e, CancelPrefix);
        KeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape || Page is not { IsDeleting: false } page || !(page.IsKeyDeleteAsked || page.IsPrefixDeleteAsked)) return;
            e.Handled = true;
            page.CancelDelete();
        };
    }

    /// <summary>A delete question gives Cancel the focus, so Escape works and Enter deletes nothing.</summary>
    private static void FocusOnOpen(AvaloniaPropertyChangedEventArgs change, Control target)
    {
        if (change.Property == IsVisibleProperty && change.NewValue is true) Dispatcher.UIThread.Post(() => target.Focus(), DispatcherPriority.Loaded);
    }

    private RedisViewModel? Page => DataContext as RedisViewModel;

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _tickTimer.Start();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _tickTimer.Stop();
        base.OnDetachedFromVisualTree(e);
    }

    private async void OnTick(object? sender, EventArgs e)
    {
        // A hidden panel asks the server for nothing.
        if (IsEffectivelyVisible && Page is { } page) await page.TickAsync();
    }

    private async void OnPrefixKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && Page is { } page) await page.BrowseAsync();
    }

    private async void OnCommandKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && Page is { } page) await page.RunCommandAsync();
    }

    private async void OnBrowse(object? sender, RoutedEventArgs e)
    {
        if (Page is { } page) await page.BrowseAsync();
    }

    private async void OnRoot(object? sender, RoutedEventArgs e)
    {
        if (Page is { } page) await page.RootAsync();
    }

    private async void OnLoadMore(object? sender, RoutedEventArgs e)
    {
        if (Page is { } page) await page.LoadMoreAsync();
    }

    private void OnCollapseAll(object? sender, RoutedEventArgs e) => Page?.CollapseAll();

    private async void OnRowClicked(object? sender, RoutedEventArgs e)
    {
        if (Page is not { } page || sender is not Control { DataContext: RedisTreeRow row }) return;
        if (row.IsKey) await page.InspectAsync(row.Path);
        else await page.ToggleAsync(row);
    }

    private async void OnRowDelete(object? sender, RoutedEventArgs e)
    {
        if (Page is not { } page || sender is not Control { DataContext: RedisTreeRow row }) return;
        if (row.IsKey) page.AskDeleteKey(row.Path);
        else await page.AskDeletePrefixAsync(row.Path);
    }

    private void OnCloseInspect(object? sender, RoutedEventArgs e) => Page?.CloseInspect();

    private async void OnRunCommand(object? sender, RoutedEventArgs e)
    {
        if (Page is { } page) await page.RunCommandAsync();
    }

    private void OnCancelDelete(object? sender, RoutedEventArgs e) => Page?.CancelDelete();

    private async void OnConfirmDeleteKey(object? sender, RoutedEventArgs e)
    {
        if (Page is { } page) await page.ConfirmDeleteKeyAsync();
    }

    private async void OnConfirmDeletePrefix(object? sender, RoutedEventArgs e)
    {
        if (Page is { } page) await page.ConfirmDeletePrefixAsync();
    }
}
