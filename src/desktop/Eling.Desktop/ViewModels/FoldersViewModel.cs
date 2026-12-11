using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CliWrap;
using Eling.Core.Workspaces;
using Eling.Desktop.Models;
using Eling.Desktop.Services;
using Microsoft.Extensions.Logging;
using ReactiveUI;
using ReactiveUI.Reactive;

namespace Eling.Desktop.ViewModels;

public class FoldersViewModel : ViewModelBase
{
    private readonly ElingApiClient _apiClient;
    private readonly ILogger<FoldersViewModel> _logger;
    private readonly MainViewModel? _mainViewModel;
    private readonly DesktopSettingsStore? _settingsStore;

    private string _selectedRoot = "";
    private string _statusText = "";
    private string _newRootPath = "";
    private bool _showBrowser;

    // Rich workspace view fields matching the web dashboard
    private string _searchQuery = "";
    private string _filterStatus = "all"; // "all" | "active" | "offline"
    private WorkspaceGroupMode _groupMode = WorkspaceGroupMode.Repo;
    private WorkspaceSortKey _sortKey = WorkspaceSortKey.Name;
    private bool _sortFlipped;
    private CancellationTokenSource? _filterCts;
    private IReadOnlyList<ProjectCodebaseStatusDto> _lastStatuses = [];
    private IReadOnlyList<string>? _lastAgentRoots;
    private Avalonia.Threading.DispatcherTimer? _metricsTimer;
    private bool _isLoading;
    private int _registeredCount;
    private int _activeInstancesCount;
    private int _activeWorkspacesCount;
    private int _totalFilesCount;
    private long _totalDbSizeBytes;
    private string _totalDbSizeDisplay = "0 B";
    private WorkspaceItemDto? _deleteTarget;

    // Delete scope flags matching dashboard delete modal
    private bool _deleteRegistry = true;
    private bool _deleteCodebaseIndex = true;
    private bool _deleteDotEling = false;

    public string SelectedRoot { get => _selectedRoot; set => this.RaiseAndSetIfChanged(ref _selectedRoot, value); }
    public string StatusText { get => _statusText; set => this.RaiseAndSetIfChanged(ref _statusText, value); }
    public string NewRootPath { get => _newRootPath; set => this.RaiseAndSetIfChanged(ref _newRootPath, value); }
    public bool ShowBrowser { get => _showBrowser; set => this.RaiseAndSetIfChanged(ref _showBrowser, value); }

    public string SearchQuery
    {
        get => _searchQuery;
        set
        {
            this.RaiseAndSetIfChanged(ref _searchQuery, value);
            _ = ApplyFilterAsync();
        }
    }

    public string FilterStatus
    {
        get => _filterStatus;
        set
        {
            this.RaiseAndSetIfChanged(ref _filterStatus, value);
            _ = ApplyFilterAsync();
        }
    }

    public bool IsLoading { get => _isLoading; set => this.RaiseAndSetIfChanged(ref _isLoading, value); }
    public int RegisteredCount { get => _registeredCount; set => this.RaiseAndSetIfChanged(ref _registeredCount, value); }
    public int ActiveInstancesCount { get => _activeInstancesCount; set => this.RaiseAndSetIfChanged(ref _activeInstancesCount, value); }
    public int ActiveWorkspacesCount { get => _activeWorkspacesCount; set => this.RaiseAndSetIfChanged(ref _activeWorkspacesCount, value); }
    public int TotalFilesCount { get => _totalFilesCount; set => this.RaiseAndSetIfChanged(ref _totalFilesCount, value); }
    public long TotalDbSizeBytes { get => _totalDbSizeBytes; set => this.RaiseAndSetIfChanged(ref _totalDbSizeBytes, value); }
    public string TotalDbSizeDisplay { get => _totalDbSizeDisplay; set => this.RaiseAndSetIfChanged(ref _totalDbSizeDisplay, value); }
    public WorkspaceItemDto? DeleteTarget { get => _deleteTarget; set => this.RaiseAndSetIfChanged(ref _deleteTarget, value); }

    public bool DeleteRegistry
    {
        get => _deleteRegistry;
        set { this.RaiseAndSetIfChanged(ref _deleteRegistry, value); this.RaisePropertyChanged(nameof(CanConfirmDelete)); }
    }

    public bool DeleteCodebaseIndex
    {
        get => _deleteCodebaseIndex;
        set { this.RaiseAndSetIfChanged(ref _deleteCodebaseIndex, value); this.RaisePropertyChanged(nameof(CanConfirmDelete)); }
    }

    public bool DeleteDotEling
    {
        get => _deleteDotEling;
        set { this.RaiseAndSetIfChanged(ref _deleteDotEling, value); this.RaisePropertyChanged(nameof(CanConfirmDelete)); }
    }

    /// <summary>A delete with every scope unchecked would remove nothing, so it is not offered.</summary>
    public bool CanConfirmDelete => DeleteRegistry || DeleteCodebaseIndex || DeleteDotEling;

    // Keep Roots collection for regression test suites and chat picker interop
    public ObservableCollection<string> Roots { get; } = [];

    // Rich workspaces list matching dashboard
    private readonly List<WorkspaceItemDto> _allWorkspaces = [];
    public ObservableCollection<WorkspaceItemDto> Workspaces { get; } = [];

    public WorkspaceGroupMode GroupMode
    {
        get => _groupMode;
        set
        {
            this.RaiseAndSetIfChanged(ref _groupMode, value);
            // A mode change is a fresh request for that mode's arrangement, so
            // the rows are rebuilt from the same answer the tree is built from.
            _ = ApplyFilterAsync(debounce: false);
        }
    }

    public WorkspaceSortKey SortKey
    {
        get => _sortKey;
        set
        {
            if (_sortKey == value) return;
            this.RaiseAndSetIfChanged(ref _sortKey, value);
            ApplySort();
        }
    }

    public bool SortFlipped
    {
        get => _sortFlipped;
        set
        {
            if (_sortFlipped == value) return;
            this.RaiseAndSetIfChanged(ref _sortFlipped, value);
            this.RaisePropertyChanged(nameof(SortDirectionGlyph));
            ApplySort();
        }
    }

    public string SortDirectionGlyph => SortFlipped ? "↓" : "↑";

    /// <summary>
    /// Re-orders the loaded rows in place and remembers the choice. The rows
    /// are already in memory, so a sort change costs no request.
    /// </summary>
    private void ApplySort()
    {
        _settingsStore?.SetWorkspaceSort(new DesktopSettingsStore.WorkspaceSortState(SortKey, SortFlipped));
        var sorted = WorkspaceSorter.Sort(Workspaces, SortKey, SortFlipped);
        Workspaces.Clear();
        foreach (var workspace in sorted) Workspaces.Add(workspace);
    }

    public ReactiveCommand<System.Reactive.Unit, System.Reactive.Unit> LoadCommand { get; }
    public ReactiveCommand<System.Reactive.Unit, System.Reactive.Unit> AddRootCommand { get; }
    public ReactiveCommand<string?, System.Reactive.Unit> RemoveRootCommand { get; }
    public ReactiveCommand<System.Reactive.Unit, System.Reactive.Unit> RefreshCommand { get; }
    public ReactiveCommand<string, System.Reactive.Unit> SwitchWorkspaceCommand { get; }

    public ReactiveCommand<string, System.Reactive.Unit> SetFilterCommand { get; }
    public ReactiveCommand<string, System.Reactive.Unit> SetGroupModeCommand { get; }
    public ReactiveCommand<string, System.Reactive.Unit> SetSortCommand { get; }
    public ReactiveCommand<System.Reactive.Unit, System.Reactive.Unit> ToggleSortDirectionCommand { get; }
    public ReactiveCommand<WorkspaceItemDto, System.Reactive.Unit> ReindexCommand { get; }
    public ReactiveCommand<WorkspaceItemDto, System.Reactive.Unit> ViewCodebaseCommand { get; }
    public ReactiveCommand<WorkspaceItemDto, System.Reactive.Unit> ToggleProcessesCommand { get; }
    public ReactiveCommand<WorkspaceItemDto, System.Reactive.Unit> PromptDeleteCommand { get; }
    public ReactiveCommand<System.Reactive.Unit, System.Reactive.Unit> ConfirmDeleteCommand { get; }
    public ReactiveCommand<System.Reactive.Unit, System.Reactive.Unit> CancelDeleteCommand { get; }

    public FoldersViewModel(
        ElingApiClient apiClient,
        ILogger<FoldersViewModel> logger,
        MainViewModel? mainViewModel = null,
        DesktopSettingsStore? settingsStore = null)
    {
        _apiClient = apiClient;
        _logger = logger;
        _mainViewModel = mainViewModel;
        _settingsStore = settingsStore;
        if (settingsStore?.GetWorkspaceSort() is { } sort)
        {
            _sortKey = sort.Key;
            _sortFlipped = sort.Flipped;
        }

        LoadCommand = ReactiveCommand.CreateFromTask(() => LoadAsync());
        AddRootCommand = ReactiveCommand.CreateFromTask(() => AddRootAsync());
        RemoveRootCommand = ReactiveCommand.CreateFromTask<string?>(target => RemoveRootAsync(target));
        RefreshCommand = ReactiveCommand.CreateFromTask(() => LoadAsync());
        SwitchWorkspaceCommand = ReactiveCommand.CreateFromTask<string>(root => SwitchWorkspaceAsync(root));

        this.WhenAnyValue(x => x.StatusText)
            .Subscribe(text =>
            {
                if (!string.IsNullOrEmpty(text) && _mainViewModel != null)
                {
                    _mainViewModel.StatusText = text;
                }
            });

        SetFilterCommand = ReactiveCommand.Create<string>(status => FilterStatus = status);
        SetGroupModeCommand = ReactiveCommand.Create<string>(mode =>
        {
            if (Enum.TryParse<WorkspaceGroupMode>(mode, true, out var m))
                GroupMode = m;
        });
        SetSortCommand = ReactiveCommand.Create<string>(key =>
        {
            if (Enum.TryParse<WorkspaceSortKey>(key, true, out var sort))
                SortKey = sort;
        });
        ToggleSortDirectionCommand = ReactiveCommand.Create(() => { SortFlipped = !SortFlipped; });
        ReindexCommand = ReactiveCommand.CreateFromTask<WorkspaceItemDto>(ws => ReindexAsync(ws));
        ViewCodebaseCommand = ReactiveCommand.Create<WorkspaceItemDto>(ws => OpenCodebaseInBrowser(ws));
        ToggleProcessesCommand = ReactiveCommand.Create<WorkspaceItemDto>(ws => ws?.ToggleExpanded());
        PromptDeleteCommand = ReactiveCommand.Create<WorkspaceItemDto>(ws =>
        {
            DeleteTarget = ws;
            DeleteRegistry = true;
            DeleteCodebaseIndex = true;
            DeleteDotEling = false;
        });
        ConfirmDeleteCommand = ReactiveCommand.CreateFromTask(() => ConfirmDeleteAsync());
        CancelDeleteCommand = ReactiveCommand.Create(() => { DeleteTarget = null; });
    }

    public int ApiLoadRetryAttempts { get; set; } = BackendResilience.DefaultAttempts;
    public TimeSpan ApiLoadRetryDelay { get; set; } = BackendResilience.BaseDelay;
    public TimeSpan ApiLoadRetryMaxDelay { get; set; } = BackendResilience.MaxDelay;

    public async Task LoadAsync()
    {
        IsLoading = true;
        try
        {
            var pipeline = BackendResilience.ForResult<IReadOnlyList<string>?>(
                static roots => roots is null,
                _logger,
                ApiLoadRetryAttempts,
                ApiLoadRetryDelay,
                ApiLoadRetryMaxDelay,
                "folder-load");

            var agentRoots = await pipeline.ExecuteAsync<IReadOnlyList<string>?>(
                _ => new ValueTask<IReadOnlyList<string>?>(_apiClient.GetWorkspacesAsync()));

            var runtimesTask = _apiClient.GetAllCoordinatorRuntimesAsync();
            var statusesTask = _apiClient.GetProjectCodebaseStatusesAsync();

            await Task.WhenAll(runtimesTask, statusesTask);

            var runtimes = await runtimesTask;
            var statuses = await statusesTask;
            _lastStatuses = statuses;
            _lastAgentRoots = agentRoots;

            Roots.Clear();
            if (agentRoots != null)
            {
                foreach (var r in agentRoots) Roots.Add(r);
            }

            var agg = WorkspaceAggregator.Aggregate(runtimes, statuses, agentRoots);

            _allWorkspaces.Clear();
            _allWorkspaces.AddRange(agg.Workspaces);

            RegisteredCount = agg.RegisteredCount;
            ActiveInstancesCount = agg.ActiveInstancesCount;
            ActiveWorkspacesCount = agg.ActiveWorkspacesCount;
            TotalFilesCount = agg.TotalFilesCount;
            TotalDbSizeBytes = agg.TotalDbSizeBytes;
            TotalDbSizeDisplay = WorkspaceItemDto.FormatBytes(agg.TotalDbSizeBytes);

            await ApplyFilterAsync(debounce: false);

            if (!Roots.Contains(SelectedRoot))
            {
                SelectedRoot = Roots.FirstOrDefault() ?? "";
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to load workspaces");
            StatusText = $"Load failed: {ex.Message}";
        }
        finally
        {
            IsLoading = false;
        }
    }

    /// <summary>
    /// Starts the 10-second metrics poll the dashboard also runs while its
    /// workspaces page is open. Rows are updated in place, so the list keeps
    /// its scroll position and expanded state.
    /// </summary>
    public void StartLiveRefresh()
    {
        _metricsTimer ??= CreateMetricsTimer();
        _metricsTimer.Start();
    }

    public void StopLiveRefresh() => _metricsTimer?.Stop();

    private Avalonia.Threading.DispatcherTimer CreateMetricsTimer()
    {
        var timer = new Avalonia.Threading.DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(10)
        };
        timer.Tick += (_, _) => _ = RefreshMetricsAsync();
        return timer;
    }

    private async Task RefreshMetricsAsync()
    {
        if (IsLoading) return;
        try
        {
            var runtimes = await _apiClient.GetAllCoordinatorRuntimesAsync();
            var agg = WorkspaceAggregator.Aggregate(runtimes, _lastStatuses, _lastAgentRoots);

            var byRoot = _allWorkspaces.ToDictionary(ws => ws.Root, StringComparer.OrdinalIgnoreCase);
            foreach (var fresh in agg.Workspaces)
            {
                if (byRoot.TryGetValue(fresh.Root, out var existing))
                {
                    existing.UpdateRuntime(fresh);
                }
            }

            ActiveInstancesCount = agg.ActiveInstancesCount;
            ActiveWorkspacesCount = agg.ActiveWorkspacesCount;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Live workspace metrics refresh failed");
        }
    }

    private async Task ApplyFilterAsync(bool debounce = true)
    {
        _filterCts?.Cancel();
        _filterCts?.Dispose();
        var cts = new CancellationTokenSource();
        _filterCts = cts;

        try
        {
            if (debounce)
            {
                await Task.Delay(150, cts.Token);
            }

            var status = FilterStatus == "all" ? null : FilterStatus;
            var q = string.IsNullOrWhiteSpace(_searchQuery) ? null : _searchQuery.Trim();
            var group = WorkspaceGroupModes.ToWireValue(_groupMode);

            var trees = await _apiClient.GetWorkspaceTreesAsync(group, status, q, cts.Token);
            if (cts.IsCancellationRequested || trees is null) return;

            var byRoot = _allWorkspaces.ToDictionary(ws => ws.Root, StringComparer.OrdinalIgnoreCase);
            var filteredWorkspaces = new List<WorkspaceItemDto>();
            foreach (var row in trees.Rows)
            {
                if (byRoot.TryGetValue(row.Root, out var existing))
                {
                    filteredWorkspaces.Add(existing);
                }
                else
                {
                    filteredWorkspaces.Add(new WorkspaceItemDto(
                        root: row.Root,
                        repositoryRoot: row.RepositoryRoot,
                        name: row.Name,
                        isRunning: row.Alive,
                        processCount: row.ProcessCount,
                        singlePid: null,
                        transport: null,
                        ownerPort: null,
                        lastHeartbeat: DateTimeOffset.UtcNow,
                        totalMemoryBytes: null,
                        totalCpuPercent: null,
                        files: 0,
                        chunks: 0,
                        lastIndexedAt: null,
                        dbFileName: null,
                        dbPath: null,
                        dbSizeBytes: 0,
                        processes: []));
                }
            }

            Workspaces.Clear();
            foreach (var ws in WorkspaceSorter.Sort(filteredWorkspaces, _sortKey, _sortFlipped)) Workspaces.Add(ws);
        }
        catch (OperationCanceledException)
        {
            // Suppressed on cancellation
            _logger.LogDebug("Workspace filter superseded/cancelled");
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to apply workspace filter");
        }
    }

    private async Task ReindexAsync(WorkspaceItemDto? ws)
    {
        if (ws == null) return;
        StatusText = $"Re-indexing {ws.Name}...";
        try
        {
            var ok = await _apiClient.ReindexCodebaseAsync(ws.Root);
            StatusText = ok ? $"Re-index started for {ws.Name}" : $"Re-index failed for {ws.Name}";
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Re-index failed");
            StatusText = $"Re-index failed: {ex.Message}";
        }
    }

    private void OpenCodebaseInBrowser(WorkspaceItemDto? ws)
    {
        if (ws == null) return;
        try
        {
            var targetParam = Uri.EscapeDataString(ws.Root);
            var url = $"{_apiClient.BaseUrl.TrimEnd('/')}/dashboard/codebase/?project={targetParam}";
            Cli.Wrap("cmd")
                .WithArguments($"/c start \"\" \"{url}\"")
                .ExecuteAsync()
                .GetAwaiter()
                .GetResult();
            StatusText = $"Opened codebase view for {ws.Name}";
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to open browser URL");
            StatusText = $"Could not open browser: {ex.Message}";
        }
    }

    private async Task ConfirmDeleteAsync()
    {
        if (DeleteTarget == null) return;
        var target = DeleteTarget;
        DeleteTarget = null;
        StatusText = $"Deleting {target.Name}...";
        try
        {
            var result = await _apiClient.DeleteProjectDetailedAsync(
                target.Root,
                deleteRegistry: DeleteRegistry,
                deleteCodebaseIndex: DeleteCodebaseIndex,
                deleteDotEling: DeleteDotEling);

            if (result.Succeeded)
            {
                StatusText = $"Deleted {target.Name}";
                await LoadAsync();
            }
            else
            {
                // A partial delete must say what survived, not just "failed".
                StatusText = $"Delete incomplete for {target.Name}: {result.WarningText}";
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Delete failed");
            StatusText = $"Delete failed: {ex.Message}";
        }
    }

    private async Task AddRootAsync()
    {
        if (string.IsNullOrWhiteSpace(NewRootPath)) return;
        _logger.LogInformation("Folders add root {Path}", NewRootPath.Trim());
        try
        {
            if (await _apiClient.AddWorkspaceAsync(NewRootPath.Trim()))
            {
                SelectedRoot = NewRootPath.Trim();
                NewRootPath = "";
                await LoadAsync();
            }
            else
            {
                StatusText = "Add failed: backend rejected the path (must exist on the backend machine).";
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to add root");
            StatusText = $"Add failed: {ex.Message}";
        }
    }

    private async Task RemoveRootAsync(string? target)
    {
        var rootToRemove = string.IsNullOrWhiteSpace(target) ? SelectedRoot : target.Trim();
        if (string.IsNullOrEmpty(rootToRemove)) return;
        _logger.LogInformation("Folders remove root {Path}", rootToRemove);
        try
        {
            if (await _apiClient.RemoveWorkspaceAsync(rootToRemove))
            {
                if (string.Equals(SelectedRoot, rootToRemove, StringComparison.OrdinalIgnoreCase))
                {
                    SelectedRoot = "";
                }

                await LoadAsync();
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to remove root");
            StatusText = $"Remove failed: {ex.Message}";
        }
    }

    public string CurrentPath { get; set; } = "";
    public FileListEntryDto? SelectedEntry { get; set; }

    public async Task SwitchWorkspaceAsync(string root)
    {
        if (string.IsNullOrWhiteSpace(root) || string.Equals(SelectedRoot, root, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        SelectedRoot = root;
        CurrentPath = "";
        SelectedEntry = null;
        await LoadAsync();
    }
}
