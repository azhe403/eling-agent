using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Avalonia.Threading;
using Eling.Desktop.Models;
using Eling.Desktop.Services;
using Microsoft.Extensions.Logging;
using ReactiveUI;
using ReactiveUI.Reactive;

namespace Eling.Desktop.ViewModels;

/// <summary>
/// The Commit Lease page: which session may commit in which checkout, live, with a way to
/// take a stuck lease away. The dashboard's page is the reference.
/// </summary>
public sealed class CommitLeaseViewModel : ViewModelBase, IDisposable
{
    private readonly ElingApiClient _api;
    private readonly ILogger<CommitLeaseViewModel> _logger;
    private readonly Stopwatch _sinceSnapshot = new();
    private CommitLeaseSnapshotDto? _snapshot;
    private SseStream? _stream;
    private DispatcherTimer? _clockTimer;
    private LeaseRow? _openLeaseRow;
    private bool _isReleaseAsked;
    private bool _isConnected;
    private bool _isReleasing;

    public CommitLeaseViewModel(
        ElingApiClient api,
        ElingInstance instance,
        DesktopSettingsStore settingsStore,
        ILogger<CommitLeaseViewModel> logger)
    {
        _api = api;
        _logger = logger;
        Scope = new WorkspaceScopeViewModel(api, instance, settingsStore, logger);
        Scope.SelectionChanged += ShowRows;
    }

    public ObservableCollection<ActiveLeaseRow> Active { get; } = [];
    public ObservableCollection<ReleasedLeaseRow> Released { get; } = [];

    /// <summary>The workspaces to show the leases of.</summary>
    public WorkspaceScopeViewModel Scope { get; }

    public ControlMessage Message { get; } = new();

    /// <summary>The lease whose details are open, if any.</summary>
    public LeaseRow? OpenRow
    {
        get => _openLeaseRow;
        private set
        {
            this.RaiseAndSetIfChanged(ref _openLeaseRow, value);
            this.RaisePropertyChanged(nameof(IsOpen));
        }
    }

    public bool IsOpen => OpenRow is not null;

    /// <summary>The open lease is about to be released by force, and the user has to confirm it.</summary>
    public bool IsReleaseAsked { get => _isReleaseAsked; private set => this.RaiseAndSetIfChanged(ref _isReleaseAsked, value); }

    public bool IsConnected
    {
        get => _isConnected;
        private set
        {
            this.RaiseAndSetIfChanged(ref _isConnected, value);
            this.RaisePropertyChanged(nameof(LiveText));
        }
    }

    public string LiveText => IsConnected ? "● Live" : "○ connecting";
    public string ActiveEmptyText => Scope.IsAllSelected ? "No active leases in any workspace. The slot is open." : "No active leases in the selected workspaces.";
    public string ReleasedEmptyText => Scope.IsAllSelected
        ? "Nothing released yet. Leases land here for a while after they let go."
        : "Nothing released in the selected workspaces yet.";
    public bool IsActiveEmpty => _snapshot is not null && Active.Count == 0;
    public bool IsReleasedEmpty => _snapshot is not null && Released.Count == 0;

    /// <summary>The page is shown.</summary>
    public Task OpenAsync() => Task.WhenAll(Scope.LoadAsync(), LoadAsync());

    public async Task LoadAsync()
    {
        var result = await _api.GetCommitLeasesAsync();
        if (result.Value is { } snapshot)
        {
            Message.Clear();
            Show(snapshot);
            return;
        }

        Message.Error(result.Failure is ApiFailure.Unsupported or ApiFailure.NotFound
            ? "Eling on this instance is too old for this page."
            : $"Could not read the leases. {result.Error}");
    }

    /// <summary>Follows the leases while the page is shown: each event carries all of them.</summary>
    public void StartLive()
    {
        if (_stream is not null) return;
        var stream = new SseStream(_api.BaseUrl, "api/events/commit-lease", _logger, _api.HttpClientFactory);
        _stream = stream;
        stream.DataReceived += data => Dispatcher.UIThread.Post(() =>
        {
            if (ReferenceEquals(_stream, stream)) OnEvent(data);
        });
        stream.StatusChanged += status => Dispatcher.UIThread.Post(() =>
        {
            if (ReferenceEquals(_stream, stream)) IsConnected = status == "connected";
        });
        stream.Start();
        _clockTimer = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background, (_, _) => Tick(_sinceSnapshot.Elapsed.TotalSeconds));
        _clockTimer.Start();
    }

    public void StopLive()
    {
        _clockTimer?.Stop();
        _clockTimer = null;
        var stream = _stream;
        _stream = null;
        stream?.Dispose();
        IsConnected = false;
    }

    /// <summary>One event of the stream: a snapshot, or a greeting to skip.</summary>
    public void OnEvent(string data)
    {
        if (!data.StartsWith('{')) return;
        try
        {
            if (JsonSerializer.Deserialize<CommitLeaseSnapshotDto>(data) is not { } snapshot) return;
            Message.Clear();
            Show(snapshot);
        }
        catch (JsonException ex)
        {
            _logger.LogWarning(ex, "A commit lease event could not be read");
        }
    }

    public void Tick(double elapsedSeconds)
    {
        foreach (var row in Active) row.Tick(elapsedSeconds);
        foreach (var row in Released) row.Tick(elapsedSeconds);
    }

    public void Open(LeaseRow row)
    {
        IsReleaseAsked = false;
        OpenRow = row;
    }

    public void AskRelease(ActiveLeaseRow row)
    {
        OpenRow = row;
        IsReleaseAsked = true;
    }

    public void Close()
    {
        if (_isReleasing) return;
        IsReleaseAsked = false;
        OpenRow = null;
    }

    /// <summary>Releases the lease that <see cref="AskRelease"/> asked about.</summary>
    public async Task ReleaseAsync()
    {
        if (_isReleasing || !IsReleaseAsked || OpenRow is not { } row) return;
        _isReleasing = true;
        try
        {
            var result = await _api.ReleaseCommitLeaseAsync(row.LeaseId, row.Checkout);
            if (result.Value is { } snapshot)
            {
                Show(snapshot);
                Message.Info($"The lease of {row.Workspace} was released.");
            }
            else if (result.Failure == ApiFailure.NotFound)
            {
                await LoadAsync();
                Message.Info($"The lease of {row.Workspace} was already gone.");
            }
            else
            {
                Message.Error($"The lease of {row.Workspace} was not released. {result.Error}");
            }
        }
        finally
        {
            _isReleasing = false;
            Close();
        }
    }

    public void Dispose()
    {
        StopLive();
        Scope.SelectionChanged -= ShowRows;
        Scope.Dispose();
    }

    private void Show(CommitLeaseSnapshotDto snapshot)
    {
        _snapshot = snapshot;
        _sinceSnapshot.Restart();
        ShowRows();
    }

    private void ShowRows()
    {
        var active = (_snapshot?.Active ?? []).Where(lease => IsShown(lease.Checkout)).ToList();
        var activeRows = new List<ActiveLeaseRow>();
        foreach (var lease in active)
        {
            var row = Active.FirstOrDefault(known => known.LeaseId == lease.LeaseId) ?? new ActiveLeaseRow(lease);
            row.Update(lease);
            row.Tick(_sinceSnapshot.Elapsed.TotalSeconds);
            activeRows.Add(row);
        }

        var releasedRows = (_snapshot?.Released ?? [])
            .Where(lease => IsShown(lease.Checkout))
            .Select(lease => Released.FirstOrDefault(known => known.LeaseId == lease.LeaseId) ?? new ReleasedLeaseRow(lease))
            .ToList();
        Replace(Active, activeRows);
        Replace(Released, releasedRows);
        if (OpenRow is { } open && !Active.Contains(open) && !Released.Contains(open)) Close();
        this.RaisePropertyChanged(nameof(ActiveEmptyText));
        this.RaisePropertyChanged(nameof(ReleasedEmptyText));
        this.RaisePropertyChanged(nameof(IsActiveEmpty));
        this.RaisePropertyChanged(nameof(IsReleasedEmpty));
    }

    private bool IsShown(string checkout) =>
        Scope.IsAllSelected || Scope.SelectedRoots.Any(root => ComparablePath(root) == ComparablePath(checkout));

    /// <summary>Ignores separators, a slash at the end and case, as the dashboard does: one lease too many is better than a hidden one.</summary>
    private static string ComparablePath(string path) => path.Replace('\\', '/').TrimEnd('/').ToUpperInvariant();

    private static void Replace<T>(ObservableCollection<T> shown, List<T> next)
    {
        if (shown.SequenceEqual(next)) return;
        shown.Clear();
        foreach (var row in next) shown.Add(row);
    }
}
