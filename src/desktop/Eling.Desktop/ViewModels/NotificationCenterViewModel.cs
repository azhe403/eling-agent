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

    public ICommand MarkAllReadCommand { get; }

    public ICommand ClearCommand { get; }

    public NotificationCenterViewModel(ElingApiClient? apiClient = null)
    {
        _apiClient = apiClient;
        MarkAllReadCommand = ReactiveCommand.CreateFromTask(MarkAllReadAsync);
        ClearCommand = ReactiveCommand.CreateFromTask(ClearAsync);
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
        }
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
