using System;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Reactive.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using Eling.Desktop.ViewModels;

namespace Eling.Desktop.Views;

public partial class ChatView : UserControl
{
    private ScrollViewer? _scrollViewer;
    private ToggleSwitch? _autoScrollToggle;
    private INotifyCollectionChanged? _currentMessagesCollection;
    private ChatViewModel? _currentViewModel;

    private bool AutoScrollEnabled => _autoScrollToggle?.IsChecked ?? true;

    public ChatView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
    }

    private void AllowRulesFlyout_Opened(object? sender, EventArgs e)
    {
        if (DataContext is ChatViewModel vm) _ = vm.AllowRules.LoadAsync();
    }

    private void InitializeComponent()
    {
        AvaloniaXamlLoader.Load(this);
    }

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        BindViewModel(DataContext as ChatViewModel);
    }

    private void OnLoaded(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        _scrollViewer = this.FindControl<ScrollViewer>("MessagesScrollViewer");
        _autoScrollToggle = this.FindControl<ToggleSwitch>("AutoScrollToggle");

        if (_scrollViewer is not null)
            _scrollViewer.ScrollChanged += OnScrollChanged;
        if (_autoScrollToggle is not null)
            _autoScrollToggle.IsCheckedChanged += OnAutoScrollToggled;

        var inputBox = this.FindControl<TextBox>("InputBox");
        inputBox?.AddHandler(
            InputElement.KeyDownEvent,
            OnInputKeyDown,
            Avalonia.Interactivity.RoutingStrategies.Tunnel);

        BindViewModel(DataContext as ChatViewModel);
        if (_currentViewModel is not null)
        {
            _ = _currentViewModel.LoadAsync();
            FollowNewContent();
        }
    }

    private void OnUnloaded(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (_scrollViewer is not null)
            _scrollViewer.ScrollChanged -= OnScrollChanged;
        if (_autoScrollToggle is not null)
            _autoScrollToggle.IsCheckedChanged -= OnAutoScrollToggled;

        UnbindViewModel();
    }

    private void BindViewModel(ChatViewModel? vm)
    {
        if (ReferenceEquals(_currentViewModel, vm))
        {
            UpdateMessagesSubscription(vm?.Messages);
            return;
        }

        UnbindViewModel();
        _currentViewModel = vm;

        if (_currentViewModel is not null)
        {
            _currentViewModel.PropertyChanged += OnViewModelPropertyChanged;
            UpdateMessagesSubscription(_currentViewModel.Messages);
        }
    }

    private void UnbindViewModel()
    {
        if (_currentViewModel is not null)
        {
            _currentViewModel.PropertyChanged -= OnViewModelPropertyChanged;
            _currentViewModel = null;
        }
        UpdateMessagesSubscription(null);
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_currentViewModel is null) return;
        if (e.PropertyName == nameof(ChatViewModel.Messages))
        {
            UpdateMessagesSubscription(_currentViewModel.Messages);
            FollowNewContent();
        }
        else if (e.PropertyName == nameof(ChatViewModel.IsBusy))
        {
            // The last text of a turn is laid out after the turn has ended.
            FollowNewContent();
        }
    }

    private void UpdateMessagesSubscription(INotifyCollectionChanged? newCollection)
    {
        if (ReferenceEquals(_currentMessagesCollection, newCollection)) return;

        if (_currentMessagesCollection is not null)
        {
            _currentMessagesCollection.CollectionChanged -= OnMessagesChanged;
        }

        _currentMessagesCollection = newCollection;

        if (_currentMessagesCollection is not null)
        {
            _currentMessagesCollection.CollectionChanged += OnMessagesChanged;
        }
    }

    private void OnAutoScrollToggled(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        FollowNewContent();
    }

    private void OnScrollChanged(object? sender, ScrollChangedEventArgs e)
    {
        if (_scrollViewer is null || _autoScrollToggle is null) return;

        var maxScroll = Math.Max(0, _scrollViewer.Extent.Height - _scrollViewer.Viewport.Height);
        var atBottom = _scrollViewer.Offset.Y >= maxScroll - 5;

        // Growing content never lowers the offset, and shrinking content leaves it at
        // the bottom, so a lower offset away from the bottom is always the user.
        if (!atBottom && e.OffsetDelta.Y < -0.5)
        {
            _autoScrollToggle.IsChecked = false;
        }
        else if (atBottom && e.OffsetDelta.Y > 0.5)
        {
            _autoScrollToggle.IsChecked = true;
        }
        else if (!atBottom && AutoScrollEnabled && _currentViewModel?.IsBusy == true
            && (e.ExtentDelta.Y > 0 || e.ViewportDelta.Y < 0))
        {
            // Text grows inside its row, which changes no collection.
            _scrollViewer.ScrollToEnd();
        }
    }

    private void OnMessagesChanged(object? sender, NotifyCollectionChangedEventArgs e) => FollowNewContent();

    private void FollowNewContent()
    {
        if (AutoScrollEnabled)
        {
            Dispatcher.UIThread.Post(ScrollToBottom, DispatcherPriority.Loaded);
        }
    }

    private void ScrollToBottom()
    {
        // The user may have scrolled up between the post and now.
        if (AutoScrollEnabled) _scrollViewer?.ScrollToEnd();
    }

    private void OnInputKeyDown(object? sender, KeyEventArgs e)
    {
        if (DataContext is not ChatViewModel vm) return;
        if (e.Key == Key.Escape && vm.IsBusy)
        {
            e.Handled = true;
            _ = vm.StopCommand.Execute().ToTask();
            return;
        }

        if (e.Key != Key.Enter || e.KeyModifiers.HasFlag(KeyModifiers.Shift)) return;
        e.Handled = true;
        _ = vm.SendCommand.Execute().ToTask();
    }

    // Executed directly instead of bound: a bound command stays disabled while its own
    // turn runs, which would block sending in a second chat.
    private void OnSendClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (DataContext is ChatViewModel vm) _ = vm.SendCommand.Execute().ToTask();
    }

    private void OnShowEarlierClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (DataContext is not ChatViewModel vm || _scrollViewer is null) return;

        // Older rows go in above, so keep the distance to the end to stay at the same text.
        var fromEnd = _scrollViewer.Extent.Height - _scrollViewer.Offset.Y;
        vm.ShowEarlier();
        _scrollViewer.UpdateLayout();
        _scrollViewer.Offset = _scrollViewer.Offset.WithY(Math.Max(0, _scrollViewer.Extent.Height - fromEnd));
    }

    private void OnRetryClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (DataContext is ChatViewModel vm) _ = vm.RetryCommand.Execute().ToTask();
    }
}
