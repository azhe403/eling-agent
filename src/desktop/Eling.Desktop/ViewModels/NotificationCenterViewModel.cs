using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using Eling.Desktop.Models;
using Eling.Desktop.Services;
using ReactiveUI;
using ReactiveUI.Reactive;

namespace Eling.Desktop.ViewModels;

/// <summary>
/// The desktop half of the notification feed: the list, the unread badge and
/// the transient toast. Frames are whole snapshots, so applying one replaces
/// the state; read/clear go through the backend and the next frame confirms.
/// </summary>
public sealed class NotificationCenterViewModel : ViewModelBase
{
    private static readonly TimeSpan ToastLifetime = TimeSpan.FromSeconds(4);

    private readonly ElingApiClient? _apiClient;
    private readonly INativeToastService? _nativeToasts;
    private readonly Func<bool>? _isOsToastEnabled;
    private readonly Action<bool>? _setOsToastEnabled;
    private readonly Func<bool>? _isWindowActive;
    private ElingNotificationDto? _latestToast;
    private int _unreadCount;
    private Timer? _toastTimer;

    public ObservableCollection<ElingNotificationDto> Notifications { get; } = [];

    public int UnreadCount
    {
        get => _unreadCount;
        private set
        {
            this.RaiseAndSetIfChanged(ref _unreadCount, value);
            this.RaisePropertyChanged(nameof(HasUnread));
        }
    }

    public bool HasUnread => UnreadCount > 0;

    public ElingNotificationDto? LatestToast
    {
        get => _latestToast;
        private set
        {
            this.RaiseAndSetIfChanged(ref _latestToast, value);
            this.RaisePropertyChanged(nameof(HasToast));
        }
    }

    public bool HasToast => LatestToast is not null;

    /// <summary>Whether this system can show notifications outside the window.</summary>
    public bool NativeToastSupported => _nativeToasts?.IsSupported ?? false;

    /// <summary>Opt-in mirror: reads and writes the persisted desktop setting.</summary>
    public bool OsToastEnabled
    {
        get => _isOsToastEnabled?.Invoke() ?? false;
        set
        {
            if (value == OsToastEnabled) return;
            _setOsToastEnabled?.Invoke(value);
            this.RaisePropertyChanged();
        }
    }

    /// <summary>What came of the test notification, shown beside its button.</summary>
    public ControlMessage TestMessage { get; } = new();

    /// <summary>Asks the system whether it can show notifications, without holding up the window.</summary>
    public async Task CheckNativeToastsAsync()
    {
        if (_nativeToasts is null) return;
        await _nativeToasts.CheckAsync();
        this.RaisePropertyChanged(nameof(NativeToastSupported));
    }

    /// <summary>The setting was changed somewhere else in the app.</summary>
    public void OnOsToastSettingChanged() => this.RaisePropertyChanged(nameof(OsToastEnabled));

    public ICommand MarkAllReadCommand { get; }

    public ICommand ClearCommand { get; }

    public ICommand TestNativeToastCommand { get; }

    public NotificationCenterViewModel(
        ElingApiClient? apiClient = null,
        INativeToastService? nativeToasts = null,
        Func<bool>? isOsToastEnabled = null,
        Action<bool>? setOsToastEnabled = null,
        Func<bool>? isWindowActive = null)
    {
        _apiClient = apiClient;
        _nativeToasts = nativeToasts;
        _isOsToastEnabled = isOsToastEnabled;
        _setOsToastEnabled = setOsToastEnabled;
        _isWindowActive = isWindowActive;
        MarkAllReadCommand = ReactiveCommand.CreateFromTask(MarkAllReadAsync);
        ClearCommand = ReactiveCommand.CreateFromTask(ClearAsync);
        TestNativeToastCommand = ReactiveCommand.CreateFromTask(ShowTestNativeToastAsync);
    }

    /// <summary>Applies one full-snapshot frame, deduped by id.</summary>
    public void ApplySnapshot(NotificationSnapshotDto snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        Notifications.Clear();
        foreach (var entry in snapshot.Notifications.DistinctBy(entry => entry.Id))
        {
            Notifications.Add(entry);
        }

        UnreadCount = snapshot.Unread;

        var attention = snapshot.Notifications.FirstOrDefault(entry => entry.ReadAt is null);
        if (attention is not null && attention.Id != LatestToast?.Id)
        {
            ShowToast(attention);
            // The native toast is the out-of-window channel: only when the
            // person opted in and the window is minimized or unfocused.
            if (!(_isWindowActive?.Invoke() ?? true) && OsToastEnabled)
            {
                _ = _nativeToasts?.ShowAsync(attention.Title, attention.Message);
            }
        }
    }

    private async Task ShowTestNativeToastAsync()
    {
        if (_nativeToasts is null) return;
        TestMessage.Clear();
        if (await _nativeToasts.ShowAsync("Eling test notification", "If you can see this, system notifications work.") is { } reason) TestMessage.Error(reason);
        else TestMessage.Info("Sent.");
    }

    private void ShowToast(ElingNotificationDto entry)
    {
        LatestToast = entry;
        _toastTimer?.Dispose();
        _toastTimer = new Timer(
            _ =>
            {
                // No UI thread outside the desktop app (unit tests): nothing to clear.
                if (Avalonia.Application.Current is null) return;
                Avalonia.Threading.Dispatcher.UIThread.Post(() => LatestToast = null);
            },
            state: null,
            dueTime: ToastLifetime,
            period: Timeout.InfiniteTimeSpan);
    }

    private async Task MarkAllReadAsync()
    {
        if (_apiClient is not null) await _apiClient.MarkAllNotificationsReadAsync();
    }

    private async Task ClearAsync()
    {
        if (_apiClient is not null) await _apiClient.ClearNotificationsAsync();
    }
}
