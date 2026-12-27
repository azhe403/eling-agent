using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Avalonia.Threading;
using Eling.Desktop.Formatting;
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
    private static readonly LeaseWorkspaceOption EveryWorkspace = new(null, "All workspaces");

    private readonly ElingApiClient _api;
    private readonly ILogger<CommitLeaseViewModel> _logger;
    private readonly Stopwatch _sinceSnapshot = new();
    private CommitLeaseSnapshotDto? _snapshot;
    private SseStream? _stream;
    private DispatcherTimer? _clockTimer;
    private LeaseWorkspaceOption _selectedWorkspace = EveryWorkspace;
    private bool _isConnected;
    private bool _isReleasing;

    public CommitLeaseViewModel(ElingApiClient api, ILogger<CommitLeaseViewModel> logger)
    {
        _api = api;
        _logger = logger;
        Workspaces = [EveryWorkspace];
    }

    public ObservableCollection<ActiveLeaseRow> Active { get; } = [];
    public ObservableCollection<ReleasedLeaseRow> Released { get; } = [];

    /// <summary>The workspaces seen so far. None is taken out, so the choice never jumps.</summary>
    public ObservableCollection<LeaseWorkspaceOption> Workspaces { get; }

    public ControlMessage Message { get; } = new();

    public LeaseWorkspaceOption SelectedWorkspace
    {
        get => _selectedWorkspace;
        set
        {
            // The list box sends null while its items change.
            if (value is null || value == _selectedWorkspace) return;
            this.RaiseAndSetIfChanged(ref _selectedWorkspace, value);
            ShowRows();
        }
    }

    public bool IsConnected
    {
        get => _isConnected;
        private set
        {
            this.RaiseAndSetIfChanged(ref _isConnected, value);
            this.RaisePropertyChanged(nameof(LiveText));
            this.RaisePropertyChanged(nameof(LiveColor));
        }
    }

    public string LiveText => IsConnected ? "● Live" : "○ Connecting…";
    public string LiveColor => IsConnected ? "#4ade80" : "#9ca3af";
    public string ActiveTitle => $"Active ({Active.Count})";
    public string ReleasedTitle => $"Recently released ({Released.Count})";
    public bool IsActiveEmpty => _snapshot is not null && Active.Count == 0;
    public bool IsReleasedEmpty => _snapshot is not null && Released.Count == 0;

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
    }

    public async Task ReleaseAsync(ActiveLeaseRow row)
    {
        if (_isReleasing) return;
        _isReleasing = true;
        try
        {
            var result = await _api.ReleaseCommitLeaseAsync(row.LeaseId, row.Checkout);
            row.KeepLease();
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
        }
    }

    public void Dispose() => StopLive();

    private void Show(CommitLeaseSnapshotDto snapshot)
    {
        _snapshot = snapshot;
        _sinceSnapshot.Restart();
        foreach (var root in (snapshot.Active ?? []).Select(lease => lease.Checkout)
                     .Concat((snapshot.Released ?? []).Select(lease => lease.Checkout)))
        {
            if (Workspaces.Any(option => option.Root is { } known && WorkspacePathComparer.Instance.Equals(known, root))) continue;
            Workspaces.Add(new LeaseWorkspaceOption(root, LeaseText.WorkspaceName(root)));
        }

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
        this.RaisePropertyChanged(nameof(ActiveTitle));
        this.RaisePropertyChanged(nameof(ReleasedTitle));
        this.RaisePropertyChanged(nameof(IsActiveEmpty));
        this.RaisePropertyChanged(nameof(IsReleasedEmpty));
    }

    private bool IsShown(string checkout) =>
        SelectedWorkspace.Root is not { } root || WorkspacePathComparer.Instance.Equals(root, checkout);

    private static void Replace<T>(ObservableCollection<T> shown, List<T> next)
    {
        if (shown.SequenceEqual(next)) return;
        shown.Clear();
        foreach (var row in next) shown.Add(row);
    }
}
