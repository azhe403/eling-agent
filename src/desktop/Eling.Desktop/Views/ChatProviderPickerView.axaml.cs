using System;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Eling.Desktop.Models;
using Eling.Desktop.ViewModels;

namespace Eling.Desktop.Views;

public partial class ChatProviderPickerView : UserControl
{
    /// <summary>What the model drop-down shows around its list: the last entry, or the error with its buttons.</summary>
    private const double AroundModelList = 110;

    private readonly Button _modelButton;
    private readonly StackPanel _modelPanel;
    private readonly ListBox _models;
    private readonly Button _refreshModels;

    public ChatProviderPickerView()
    {
        AvaloniaXamlLoader.Load(this);
        _modelButton = this.FindControl<Button>("ModelButton")!;
        _modelPanel = this.FindControl<StackPanel>("ModelPanel")!;
        _models = this.FindControl<ListBox>("ModelList")!;
        _refreshModels = this.FindControl<Button>("RefreshModelsButton")!;
        _models.AddHandler(KeyDownEvent, OnModelKeyDown, RoutingStrategies.Tunnel);
        _models.AddHandler(PointerReleasedEvent, OnModelPointerReleased, RoutingStrategies.Bubble, handledEventsToo: true);
        _models.SelectionChanged += (_, _) => FocusSelectedModel();
        _models.PropertyChanged += OnModelListChanged;
        _refreshModels.KeyDown += OnRefreshKeyDown;
    }

    private ChatProviderPickerViewModel? ViewModel => DataContext as ChatProviderPickerViewModel;

    private bool IsModelListOpen => _modelButton.Flyout?.IsOpen == true;

    private void OnOptionClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: ChatProviderOption option } || ViewModel is not { } vm) return;
        var button = this.FindControl<Button>("ProviderButton");
        button?.Flyout?.Hide();
        vm.ChooseProvider(option);
        button?.Focus();
    }

    private async void OnModelsOpened(object? sender, EventArgs e)
    {
        FitModelList();
        SelectCurrentModel();
        if (ViewModel is { } vm) await vm.OnModelsOpenedAsync();
    }

    /// <summary>Keeps the drop-down inside the window, also in a small one.</summary>
    private void FitModelList()
    {
        if (TopLevel.GetTopLevel(this) is not { } window || _modelButton.TranslatePoint(new Point(0, _modelButton.Bounds.Height), window) is not { } corner) return;
        _models.MaxHeight = Math.Clamp(window.Bounds.Height - corner.Y - AroundModelList, 90, 320);
        _modelPanel.MaxWidth = Math.Clamp(window.Bounds.Width - corner.X - 40, _modelPanel.MinWidth, 340);
    }

    private void OnModelListChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        // The models arrived while the drop-down is open.
        if (e.Property == ItemsControl.ItemsSourceProperty && IsModelListOpen) Dispatcher.UIThread.Post(SelectCurrentModel, DispatcherPriority.Loaded);
    }

    private void SelectCurrentModel()
    {
        if (_models.ItemCount == 0) return;
        _models.SelectedIndex = Math.Max(0, _models.Items.OfType<ChatModelOption>().ToList().FindIndex(model => model.IsSelected));
        FocusSelectedModel();
    }

    /// <summary>The focus follows the selection, so typing a name and then the arrow keys go on from there.</summary>
    private void FocusSelectedModel()
    {
        if (!IsModelListOpen || _models.SelectedIndex < 0) return;
        _models.ScrollIntoView(_models.SelectedIndex);
        _models.UpdateLayout();
        _models.ContainerFromIndex(_models.SelectedIndex)?.Focus(NavigationMethod.Directional);
    }

    private void OnModelKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key is Key.Enter or Key.Space)
        {
            e.Handled = true;
            ChooseSelectedModel();
        }
        else if (e.Key == Key.Down && _models.SelectedIndex == _models.ItemCount - 1 && _refreshModels.IsVisible)
        {
            e.Handled = true;
            _refreshModels.Focus(NavigationMethod.Directional);
        }
    }

    private void OnRefreshKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Up) return;
        e.Handled = true;
        FocusSelectedModel();
    }

    private void OnModelPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        // Not for the scroll bar, which lies in the list as well.
        if ((e.Source as Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true) is not null) ChooseSelectedModel();
    }

    private void ChooseSelectedModel()
    {
        if (_models.SelectedItem is not ChatModelOption model) return;
        _modelButton.Flyout?.Hide();
        ViewModel?.ChooseModel(model);
        _modelButton.Focus();
    }

    private void OnOpenProviders(object? sender, RoutedEventArgs e)
    {
        _modelButton.Flyout?.Hide();
        ViewModel?.OpenProviders();
    }
}
