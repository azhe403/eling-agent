using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using Eling.Core.Workspaces;
using Eling.Desktop.Models;
using Eling.Desktop.Services;
using Microsoft.Extensions.Logging;
using ReactiveUI;
using ReactiveUI.Reactive;

namespace Eling.Desktop.ViewModels;

/// <summary>
/// The Codebase page: workspace-scoped index status, full-text search over the
/// index (content, path or file match), a file viewer and an index rebuild.
/// The dashboard's codebase page is the reference; the endpoints are shared.
/// </summary>
public class CodebaseViewModel : ViewModelBase, IDisposable
{
    /// <summary>The limit ladder's ceiling, the same bound the backend enforces.</summary>
    private const int LadderMax = 20000;

    private readonly ElingApiClient _apiClient;
    private readonly InstanceAddress _address;
    private readonly ElingInstance _instance;
    private readonly ILogger<CodebaseViewModel> _logger;
    private readonly ILoggerFactory _loggerFactory;
    private readonly DesktopSettingsStore? _settingsStore;
    private readonly Func<Action, bool> _uiDispatcher;
    private readonly WorkspaceExpansionState _workspaceExpansion = new();

    private List<MemoryWorkspaceNode> _workspaceRoots = [];
    private WorkspaceTreesDto? _trees;
    private CancellationTokenSource? _workspaceTreesCts;
    private CancellationTokenSource? _searchCts;
    private DispatcherTimer? _debounceTimer;
    private DispatcherTimer? _rebuildPollTimer;
    private DispatcherTimer? _healthTimer;
    private CodebaseRebuildStream? _rebuildStream;
    private int _searchSeq;
    private bool _loaded;
    private bool _workspacesLoadedOnce;
    private bool _suppressWorkspaceReload;

    private int _workspaceGroupMode;
    private bool _allSelected = true;

    private CodebaseStatusDto? _status;
    private bool _statusLoading;
    private string _statusError = "";

    private CodebaseSearchTab? _activeTab;
    private int _limit = 20;
    private bool _searching;
    private string _searchError = "";
    private CodebaseSearchStatsDto? _stats;
    private bool _hasSearched;
    private readonly List<CodebaseResultRow> _topRows = [];

    private string _rebuildMode = "incremental";
    private CodebaseRebuildProgressDto? _rebuildProgress;
    private bool _rebuildStarting;
    private string? _rebuildJobId;
    private string? _restoredRebuildJobId;

    private bool _isFileOpen;

    public CodebaseViewModel(
        ElingApiClient apiClient,
        InstanceAddress address,
        ElingInstance instance,
        CodebaseFileViewModel fileViewer,
        ILogger<CodebaseViewModel> logger,
        ILoggerFactory loggerFactory,
        DesktopSettingsStore? settingsStore = null,
        Func<Action, bool>? uiDispatcher = null)
    {
        _apiClient = apiClient;
        _address = address;
        _instance = instance;
        _logger = logger;
        _loggerFactory = loggerFactory;
        _settingsStore = settingsStore;
        _workspaceGroupMode = (int)Eling.Core.Workspaces.WorkspaceGroupMode.Repo;
        FileViewer = fileViewer;
        FileViewer.RequestClose += CloseFile;
        // Streaming updates must land on the UI thread in production. Tests
        // have no message loop, so they inject an inline dispatcher.
        _uiDispatcher = uiDispatcher ?? (action =>
        {
            if (Dispatcher.UIThread.CheckAccess())
            {
                action();
                return true;
            }

            Dispatcher.UIThread.Post(action);
            return false;
        });

        RestoreUiState();

        RefreshStatusCommand = ReactiveCommand.CreateFromTask(() => LoadStatusAsync());
        SearchCommand = ReactiveCommand.CreateFromTask(() => RunSearchAsync());
        SetSearchScopeCommand = ReactiveCommand.Create<string>(scope =>
        {
            if (!string.IsNullOrWhiteSpace(scope)) SearchScope = scope;
        });
        SetRebuildModeCommand = ReactiveCommand.Create<string>(mode =>
        {
            if (!string.IsNullOrWhiteSpace(mode)) RebuildMode = mode;
        });
        RebuildCommand = ReactiveCommand.CreateFromTask(RebuildAsync);
        OpenFileCommand = ReactiveCommand.CreateFromTask<CodebaseResultRow>(OpenFileAsync);
        CloseFileCommand = ReactiveCommand.Create(CloseFile);
        AddTabCommand = ReactiveCommand.Create(AddTab);
        ActivateTabCommand = ReactiveCommand.Create<CodebaseSearchTab>(ActivateTab);
        CloseTabCommand = ReactiveCommand.Create<CodebaseSearchTab>(CloseTab);

        SelectAllCommand = ReactiveCommand.Create(() => { AllSelected = true; });
        SelectOnlyWorkspaceCommand = ReactiveCommand.Create<WorkspaceItem>(item =>
        {
            if (item is null) return;
            ApplyWorkspaceSelection(
                () => MemoryWorkspaceSelection.SelectOnly(Workspaces, item),
                false);
        });
        ToggleWorkspaceGroupCommand = ReactiveCommand.Create<MemoryWorkspaceNode>(node =>
        {
            if (node is null) return;
            ApplyWorkspaceSelection(() => MemoryWorkspaceSelection.ToggleGroup(node.Group));
        });
        ToggleWorkspaceExpansionCommand = ReactiveCommand.Create<MemoryWorkspaceNode>(node =>
        {
            if (node is null) return;
            node.IsExpanded = !node.IsExpanded;
            _workspaceExpansion.Set(node.Id, node.IsExpanded);
            _ = PersistWorkspaceExpansionAsync();
            RebuildVisibleWorkspaces();
        });
        SetWorkspaceGroupModeCommand = ReactiveCommand.Create<string>(mode =>
        {
            if (!int.TryParse(mode, out var parsed)) return;
            if (parsed < (int)Eling.Core.Workspaces.WorkspaceGroupMode.Flat
                || parsed > (int)Eling.Core.Workspaces.WorkspaceGroupMode.Folder) return;
            if (WorkspaceGroupMode == parsed) return;
            WorkspaceGroupMode = parsed;
            _ = LoadWorkspaceTreesAsync();
        });
    }

    public CodebaseFileViewModel FileViewer { get; }

    public ObservableCollection<WorkspaceItem> Workspaces { get; } = [];
    public ObservableCollection<MemoryWorkspaceNode> VisibleWorkspaces { get; } = [];
    public ObservableCollection<CodebaseResultRow> Results { get; } = [];
    public ObservableCollection<CodebaseSearchTab> Tabs { get; } = [];
    public ObservableCollection<int> LimitOptions { get; } = [];

    public ReactiveCommand<System.Reactive.Unit, System.Reactive.Unit> RefreshStatusCommand { get; }
    public ReactiveCommand<System.Reactive.Unit, System.Reactive.Unit> SearchCommand { get; }
    public ReactiveCommand<string, System.Reactive.Unit> SetSearchScopeCommand { get; }
    public ReactiveCommand<string, System.Reactive.Unit> SetRebuildModeCommand { get; }
    public ReactiveCommand<System.Reactive.Unit, System.Reactive.Unit> RebuildCommand { get; }
    public ReactiveCommand<CodebaseResultRow, System.Reactive.Unit> OpenFileCommand { get; }
    public ReactiveCommand<System.Reactive.Unit, System.Reactive.Unit> CloseFileCommand { get; }
    public ReactiveCommand<System.Reactive.Unit, System.Reactive.Unit> AddTabCommand { get; }
    public ReactiveCommand<CodebaseSearchTab, System.Reactive.Unit> ActivateTabCommand { get; }
    public ReactiveCommand<CodebaseSearchTab, System.Reactive.Unit> CloseTabCommand { get; }
    public ReactiveCommand<System.Reactive.Unit, System.Reactive.Unit> SelectAllCommand { get; }
    public ReactiveCommand<WorkspaceItem, System.Reactive.Unit> SelectOnlyWorkspaceCommand { get; }
    public ReactiveCommand<MemoryWorkspaceNode, System.Reactive.Unit> ToggleWorkspaceGroupCommand { get; }
    public ReactiveCommand<MemoryWorkspaceNode, System.Reactive.Unit> ToggleWorkspaceExpansionCommand { get; }
    public ReactiveCommand<string, System.Reactive.Unit> SetWorkspaceGroupModeCommand { get; }

    // ----- Workspace scope ------------------------------------------------

    public bool HasNoWorkspaces => Workspaces.Count == 0;

    public int WorkspaceGroupMode
    {
        get => _workspaceGroupMode;
        set => this.RaiseAndSetIfChanged(ref _workspaceGroupMode, value);
    }

    public bool AllSelected
    {
        get => _allSelected;
        set
        {
            if (_allSelected == value) return;
            ApplyWorkspaceSelection(() => MemoryWorkspaceSelection.SetAll(Workspaces, value), value);
        }
    }

    public string AllWorkspacesBackground => AllSelected ? "#27272a" : "Transparent";

    public IReadOnlyList<WorkspaceItem> SelectedWorkspaces => Workspaces.Where(w => w.IsSelected).ToList();

    public int SelectedWorkspaceCount => Workspaces.Count(w => w.IsSelected);

    public string ScopeDisplay => AllSelected || SelectedWorkspaceCount == 0
        ? "All workspaces"
        : string.Join(", ", SelectedWorkspaces.Select(w => w.Name));

    private IReadOnlyList<string>? SelectedRootsOrNull() =>
        AllSelected || SelectedWorkspaceCount == 0
            ? null
            : SelectedWorkspaces.Select(w => w.Root).ToArray();

    private void ApplyWorkspaceSelection(Action change, bool? allSelected = null)
    {
        _suppressWorkspaceReload = true;
        try
        {
            change();
        }
        finally
        {
            _suppressWorkspaceReload = false;
        }

        NotifyWorkspaceSelectionChanged(allSelected);
    }

    private void OnWorkspaceSelectionChanged(object? sender, EventArgs e)
    {
        if (!_suppressWorkspaceReload)
        {
            NotifyWorkspaceSelectionChanged();
        }
    }

    private void NotifyWorkspaceSelectionChanged(bool? allSelected = null)
    {
        var nextAll = allSelected ?? (Workspaces.Count > 0 && Workspaces.All(w => w.IsSelected));
        if (_allSelected != nextAll)
        {
            _allSelected = nextAll;
            this.RaisePropertyChanged(nameof(AllSelected));
        }

        this.RaisePropertyChanged(nameof(AllWorkspacesBackground));
        this.RaisePropertyChanged(nameof(ScopeDisplay));
        this.RaisePropertyChanged(nameof(SelectedWorkspaceCount));
        MemoryWorkspaceTree.RefreshAggregates(_workspaceRoots);
        SyncSelectionToActiveTab();
        PersistUiState();
        _ = LoadStatusAsync();
        _ = RunSearchAsync(silent: true);
    }

    /// <summary>Keeps the active tab's stored selection in step with the checkboxes.</summary>
    private void SyncSelectionToActiveTab()
    {
        if (_activeTab is null) return;
        _activeTab.AllSelected = _allSelected;
        _activeTab.SelectedRoots = _allSelected || SelectedWorkspaceCount == 0
            ? []
            : SelectedWorkspaces.Select(w => w.Root).ToArray();
    }

    /// <summary>Puts a tab's stored selection back on the checkboxes without triggering a reload.</summary>
    private void ApplyTabSelection(CodebaseSearchTab tab)
    {
        _suppressWorkspaceReload = true;
        try
        {
            if (tab.AllSelected || tab.SelectedRoots.Count == 0)
            {
                MemoryWorkspaceSelection.SetAll(Workspaces, true);
            }
            else
            {
                var roots = new HashSet<string>(tab.SelectedRoots, StringComparer.OrdinalIgnoreCase);
                foreach (var workspace in Workspaces)
                {
                    workspace.IsSelected = roots.Contains(workspace.Root);
                }
            }
        }
        finally
        {
            _suppressWorkspaceReload = false;
        }

        _allSelected = Workspaces.Count == 0 || Workspaces.All(w => w.IsSelected);
        this.RaisePropertyChanged(nameof(AllSelected));
        this.RaisePropertyChanged(nameof(AllWorkspacesBackground));
        this.RaisePropertyChanged(nameof(ScopeDisplay));
        this.RaisePropertyChanged(nameof(SelectedWorkspaceCount));
        MemoryWorkspaceTree.RefreshAggregates(_workspaceRoots);
    }

    /// <summary>Opens this page focused on one workspace (the Workspaces page's Codebase button).</summary>
    public void FocusWorkspace(string root)
    {
        var item = Workspaces.FirstOrDefault(w =>
            string.Equals(w.Root, root, StringComparison.OrdinalIgnoreCase));
        if (item is null) return;
        ApplyWorkspaceSelection(() => MemoryWorkspaceSelection.SelectOnly(Workspaces, item), false);
    }

    // ----- Status tiles ---------------------------------------------------

    public CodebaseStatusDto? Status
    {
        get => _status;
        private set
        {
            this.RaiseAndSetIfChanged(ref _status, value);
            this.RaisePropertyChanged(nameof(ScopeLine));
        }
    }

    public bool StatusLoading
    {
        get => _statusLoading;
        private set => this.RaiseAndSetIfChanged(ref _statusLoading, value);
    }

    public string StatusError
    {
        get => _statusError;
        private set
        {
            this.RaiseAndSetIfChanged(ref _statusError, value);
            this.RaisePropertyChanged(nameof(HasStatusError));
            UpdateHealthProbe();
        }
    }

    public bool HasStatusError => !string.IsNullOrEmpty(StatusError);

    public string ScopeLine
    {
        get
        {
            if (Status is null) return "";
            var watcher = Status.WatcherActive ? " \u00b7 watcher on" : " \u00b7 watcher off";
            if (string.Equals(Status.Scope, "project", StringComparison.OrdinalIgnoreCase))
            {
                return $"Project: {WorkspaceName(Status.Roots?.FirstOrDefault())}{watcher}";
            }

            var count = Status.ProjectCount;
            return $"Tiles cover {count} {(count == 1 ? "project" : "projects")} in scope{watcher}";
        }
    }

    /// <summary>
    /// While a status or search error is on screen the tiles are known-bad, so
    /// re-check until the backend answers again; each success clears its error,
    /// which stops this probe (self-stopping, like the dashboard's).
    /// </summary>
    private void UpdateHealthProbe()
    {
        if (!HasStatusError && !HasSearchError)
        {
            _healthTimer?.Stop();
            return;
        }

        if (_healthTimer == null)
        {
            _healthTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
            _healthTimer.Tick += (_, _) =>
            {
                if (!HasStatusError && !HasSearchError)
                {
                    _healthTimer?.Stop();
                    return;
                }

                _ = LoadStatusAsync();
                _ = RunSearchAsync(silent: true);
            };
        }

        _healthTimer.Start();
    }

    // ----- Search tabs and query -----------------------------------------

    public CodebaseSearchTab? ActiveTab => _activeTab;

    public string Query
    {
        get => _activeTab?.Query ?? "";
        set
        {
            if (_activeTab is null || _activeTab.Query == value) return;
            _activeTab.Query = value;
            this.RaisePropertyChanged(nameof(Query));
            PersistUiState();
            if (string.IsNullOrWhiteSpace(value))
            {
                _debounceTimer?.Stop();
                _ = RunSearchAsync();
            }
            else
            {
                ScheduleSearch();
            }
        }
    }

    public string SearchScope
    {
        get => _activeTab?.SearchScope ?? "content";
        set
        {
            if (_activeTab is null || _activeTab.SearchScope == value) return;
            _activeTab.SearchScope = value;
            this.RaisePropertyChanged(nameof(SearchScope));
            RaiseScopeFlags();
            _debounceTimer?.Stop();
            PersistUiState();
            _ = RunSearchAsync();
        }
    }

    private void RaiseScopeFlags()
    {
        this.RaisePropertyChanged(nameof(IsContentScope));
        this.RaisePropertyChanged(nameof(IsPathScope));
        this.RaisePropertyChanged(nameof(IsFileScope));
        this.RaisePropertyChanged(nameof(SearchPlaceholder));
    }

    public bool IsContentScope => SearchScope == "content";
    public bool IsPathScope => SearchScope == "path";
    public bool IsFileScope => SearchScope == "file";

    public string SearchPlaceholder => SearchScope switch
    {
        "path" => "Type a path to match\u2026",
        "file" => "Type a file name to match\u2026",
        _ => "Type to search\u2026"
    };

    public int Limit
    {
        get => _limit;
        set
        {
            if (_limit == value || value < 1) return;
            this.RaiseAndSetIfChanged(ref _limit, value);
            RebuildLimitOptions();
            PersistUiState();
            if (!string.IsNullOrWhiteSpace(Query))
            {
                _ = RunSearchAsync();
            }
        }
    }

    private static string NormalizeScope(string? scope) => scope?.Trim().ToLowerInvariant() switch
    {
        "path" => "path",
        "file" => "file",
        _ => "content"
    };

    private static string NewTabId() => Guid.NewGuid().ToString("N")[..8];

    private void RestoreUiState()
    {
        var state = _settingsStore?.GetInstanceUiState(_instance.Id)?.CodebaseUi;
        _limit = state?.Limit is > 0 ? state.Limit : 20;
        _restoredRebuildJobId = state?.RebuildJobId;
        foreach (var tab in state?.Tabs ?? [])
        {
            Tabs.Add(new CodebaseSearchTab(
                tab.Id,
                tab.Query ?? "",
                NormalizeScope(tab.SearchScope),
                tab.AllSelected,
                tab.SelectedRoots ?? []));
        }

        _activeTab = Tabs.FirstOrDefault(t => t.Id == state?.ActiveTabId) ?? Tabs.FirstOrDefault();
        if (_activeTab is null)
        {
            _activeTab = new CodebaseSearchTab(NewTabId(), "", "content", true, []);
            Tabs.Add(_activeTab);
        }

        foreach (var tab in Tabs)
        {
            tab.IsActive = ReferenceEquals(tab, _activeTab);
        }

        RebuildLimitOptions();
    }

    private void ActivateTab(CodebaseSearchTab? tab)
    {
        if (tab is null || ReferenceEquals(tab, _activeTab)) return;
        _activeTab = tab;
        foreach (var candidate in Tabs)
        {
            candidate.IsActive = ReferenceEquals(candidate, tab);
        }

        this.RaisePropertyChanged(nameof(ActiveTab));
        this.RaisePropertyChanged(nameof(Query));
        this.RaisePropertyChanged(nameof(SearchScope));
        RaiseScopeFlags();
        ApplyTabSelection(tab);
        Stats = tab.Stats;
        RebuildLimitOptions();
        PersistUiState();
        _ = RunSearchAsync();
    }

    private void AddTab()
    {
        var tab = new CodebaseSearchTab(
            NewTabId(),
            "",
            "content",
            _allSelected,
            _allSelected ? [] : SelectedWorkspaces.Select(w => w.Root).ToArray());
        Tabs.Add(tab);
        ActivateTab(tab);
    }

    private void CloseTab(CodebaseSearchTab? tab)
    {
        if (tab is null) return;
        var index = Tabs.IndexOf(tab);
        if (index < 0) return;
        Tabs.Remove(tab);
        if (Tabs.Count == 0)
        {
            Tabs.Add(new CodebaseSearchTab(NewTabId(), "", "content", true, []));
        }

        if (ReferenceEquals(_activeTab, tab))
        {
            _activeTab = null;
            ActivateTab(Tabs[Math.Min(index, Tabs.Count - 1)]);
        }

        PersistUiState();
    }

    private void PersistUiState()
    {
        if (_settingsStore is null || _activeTab is null) return;
        SyncSelectionToActiveTab();
        var current = _settingsStore.GetInstanceUiState(_instance.Id) ??
            new DesktopSettingsStore.InstanceUiState(null, null, null, null);
        _settingsStore.SetInstanceUiState(_instance.Id, current with
        {
            CodebaseUi = new DesktopSettingsStore.CodebaseUiState(
                _limit,
                _activeTab.Id,
                _rebuildJobId,
                Tabs.Select(tab => new DesktopSettingsStore.CodebaseTabState(
                    tab.Id,
                    tab.Query,
                    tab.SearchScope,
                    tab.AllSelected,
                    tab.SelectedRoots.ToArray())).ToArray()),
        });
    }

    // ----- Stats and result limit ----------------------------------------

    public CodebaseSearchStatsDto? Stats
    {
        get => _stats;
        private set
        {
            this.RaiseAndSetIfChanged(ref _stats, value);
            this.RaisePropertyChanged(nameof(StatsText));
            this.RaisePropertyChanged(nameof(HasStats));
            if (_activeTab is not null)
            {
                _activeTab.Stats = value;
            }

            RebuildLimitOptions();
        }
    }

    public bool HasStats => Stats is not null;

    public string StatsText
    {
        get
        {
            if (Stats is null) return "";
            return $"{Stats.Hits} hits \u00b7 {Stats.Files} files \u00b7 {Stats.TotalHits} total \u00b7 {Stats.TookMs} ms \u00b7 {Stats.WorkspacesWithHits}/{Stats.Workspaces} workspaces";
        }
    }

    /// <summary>
    /// The 1-2-5 geometric ladder the dashboard renders in full: lowering the
    /// limit is always one click, and the ladder grows to cover the current
    /// match count instead of sliding a window over it.
    /// </summary>
    private static List<int> BuildLimitLadder(int cover)
    {
        var options = new List<int>();
        var ceiling = Math.Min(Math.Max(cover, 200), LadderMax);
        var value = 5;
        while (true)
        {
            options.Add(value);
            if (value >= ceiling) break;
            value = options.Count % 3 == 0 ? (int)Math.Round(value * 2.5) : value * 2;
        }

        return options;
    }

    private void RebuildLimitOptions()
    {
        var cover = Math.Max(Math.Max(Stats?.TotalHits ?? 0, Stats?.Hits ?? 0), _limit);
        var options = BuildLimitLadder(cover);
        LimitOptions.Clear();
        foreach (var option in options)
        {
            LimitOptions.Add(option);
        }
    }

    // ----- Search ---------------------------------------------------------

    public bool Searching
    {
        get => _searching;
        private set
        {
            this.RaiseAndSetIfChanged(ref _searching, value);
            this.RaisePropertyChanged(nameof(ShowEmptyState));
        }
    }

    public string SearchError
    {
        get => _searchError;
        private set
        {
            this.RaiseAndSetIfChanged(ref _searchError, value);
            this.RaisePropertyChanged(nameof(HasSearchError));
            UpdateHealthProbe();
        }
    }

    public bool HasSearchError => !string.IsNullOrEmpty(SearchError);

    public bool HasResults => Results.Count > 0;

    public bool ShowEmptyState => !Searching && Results.Count == 0;

    public string EmptyResultsText
    {
        get
        {
            if (!_hasSearched) return "No recently indexed files.";
            if (SearchScope == "content") return "No matches.";
            return $"No file matches \u201c{Query.Trim()}\u201d.";
        }
    }

    private void ScheduleSearch()
    {
        if (_debounceTimer == null)
        {
            _debounceTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
            _debounceTimer.Tick += (_, _) =>
            {
                _debounceTimer?.Stop();
                _ = RunSearchAsync();
            };
        }

        _debounceTimer.Stop();
        _debounceTimer.Start();
    }

    private void RaiseResults()
    {
        this.RaisePropertyChanged(nameof(HasResults));
        this.RaisePropertyChanged(nameof(ShowEmptyState));
        this.RaisePropertyChanged(nameof(EmptyResultsText));
    }

    /// <summary>Searches at once, dropping the pending debounce (Enter in the query box).</summary>
    public Task SearchNowAsync()
    {
        _debounceTimer?.Stop();
        return RunSearchAsync();
    }

    private async Task RunSearchAsync(bool silent = false)
    {
        var seq = ++_searchSeq;
        _searchCts?.Cancel();
        _searchCts?.Dispose();
        var cts = new CancellationTokenSource();
        _searchCts = cts;

        var query = Query?.Trim() ?? "";
        var roots = SelectedRootsOrNull();
        if (!silent) Searching = true;
        SearchError = "";

        try
        {
            var response = await _apiClient.SearchCodebaseAsync(query, SearchScope, Limit, roots, cts.Token);
            if (seq != _searchSeq || cts.IsCancellationRequested)
            {
                return;
            }

            if (response is null)
            {
                if (!silent) SearchError = "Search failed: the backend did not respond.";
                return;
            }

            var showWorkspace = AllSelected || SelectedWorkspaceCount > 1;
            var rows = new List<CodebaseResultRow>();
            if (response.Hits.Count > 0)
            {
                rows.AddRange(response.Hits.Select(hit => ToRow(hit, showWorkspace)));
            }
            else
            {
                rows.AddRange(response.Files.Select(file => ToRow(file, showWorkspace)));
            }

            _hasSearched = query.Length > 0;
            if (!_hasSearched)
            {
                _topRows.Clear();
                _topRows.AddRange(rows);
            }
            else if (string.Equals(response.Mode, "search", StringComparison.OrdinalIgnoreCase)
                     && response.Hits.Count == 0
                     && _topRows.Count > 0)
            {
                // The dashboard falls back to the recent-files listing when a
                // content search finds nothing.
                rows = [.. _topRows];
            }

            Results.Clear();
            foreach (var row in rows)
            {
                Results.Add(row);
            }

            Stats = response.Stats;
            RaiseResults();
        }
        catch (OperationCanceledException)
        {
            _logger.LogDebug("Codebase search superseded or cancelled");
        }
        catch (Exception ex)
        {
            if (seq == _searchSeq)
            {
                _logger.LogError(ex, "Codebase search failed");
                if (!silent) SearchError = $"Search failed: {ex.Message}";
            }
        }
        finally
        {
            if (seq == _searchSeq)
            {
                Searching = false;
                RaiseResults();
            }
        }
    }

    private static CodebaseResultRow ToRow(CodebaseHitDto hit, bool showWorkspace) => new(
        hit.ProjectRoot,
        hit.Path,
        hit.StartLine,
        hit.EndLine,
        hit.Content,
        hit.Score,
        null,
        null,
        showWorkspace ? WorkspaceName(hit.ProjectRoot) : null);

    private static CodebaseResultRow ToRow(CodebaseFileResultDto file, bool showWorkspace) => new(
        file.ProjectRoot,
        file.Path,
        null,
        null,
        null,
        null,
        file.ChunkCount,
        file.LastIndexedAt,
        showWorkspace ? WorkspaceName(file.ProjectRoot) : null);

    // ----- File viewer ----------------------------------------------------

    public bool IsFileOpen
    {
        get => _isFileOpen;
        private set => this.RaiseAndSetIfChanged(ref _isFileOpen, value);
    }

    private async Task OpenFileAsync(CodebaseResultRow? row)
    {
        if (row is null) return;
        IsFileOpen = true;
        await FileViewer.OpenAsync(row.ToSelectedFile());
    }

    private void CloseFile()
    {
        IsFileOpen = false;
        FileViewer.Close();
    }

    /// <summary>Escape in the view: closes the viewer when it is open.</summary>
    public void CloseFilePanel()
    {
        if (IsFileOpen)
        {
            CloseFile();
        }
    }

    // ----- Rebuild --------------------------------------------------------

    public string RebuildMode
    {
        get => _rebuildMode;
        set
        {
            if (_rebuildMode == value) return;
            this.RaiseAndSetIfChanged(ref _rebuildMode, value);
            this.RaisePropertyChanged(nameof(RebuildButtonText));
        }
    }

    public string RebuildButtonText => RebuildMode == "full" ? "Rebuild Full" : "Rebuild Incremental";

    public CodebaseRebuildProgressDto? RebuildProgress
    {
        get => _rebuildProgress;
        private set
        {
            this.RaiseAndSetIfChanged(ref _rebuildProgress, value);
            RaiseRebuildState();
        }
    }

    public bool Rebuilding => _rebuildStarting || RebuildProgress?.IsRunning == true;

    public bool HasRebuildReport => RebuildProgress is not null
        && ((RebuildProgress.Total > 0) || (RebuildProgress.SkippedRoots?.Count ?? 0) > 0);

    public string RebuildTitle => RebuildProgress is null
        ? ""
        : RebuildProgress.IsRunning ? "Rebuilding\u2026" : "Rebuild finished";

    public string RebuildDetail
    {
        get
        {
            if (RebuildProgress is null) return "";
            var total = RebuildProgress.Total;
            return $"{RebuildProgress.Done}/{total} {(total == 1 ? "project" : "projects")} \u00b7 {(RebuildProgress.Full ? "full re-index" : "incremental")} \u00b7 {RebuildProgress.Scope}";
        }
    }

    public string RebuildCurrentProjectText => RebuildProgress?.CurrentProject is { Length: > 0 } root
        ? $"Indexing {WorkspaceName(root)}"
        : "";

    public string RebuildErrorText => RebuildProgress?.Error is { Length: > 0 } error
        ? $"Job aborted: {error}"
        : "";

    public string RebuildFailuresText
    {
        get
        {
            var failed = RebuildProgress?.Results?.Where(r => !r.Ok).ToList() ?? [];
            return failed.Count == 0
                ? ""
                : string.Join("\n", failed.Select(r => $"{WorkspaceName(r.ProjectRoot)}: {r.Error}"));
        }
    }

    public string RebuildSkippedText
    {
        get
        {
            var skipped = RebuildProgress?.SkippedRoots?.Count ?? 0;
            if (skipped == 0) return "";
            return $"{skipped} {(skipped == 1 ? "project has" : "projects have")} no index yet and {(skipped == 1 ? "was" : "were")} skipped";
        }
    }

    private void RaiseRebuildState()
    {
        this.RaisePropertyChanged(nameof(Rebuilding));
        this.RaisePropertyChanged(nameof(HasRebuildReport));
        this.RaisePropertyChanged(nameof(RebuildTitle));
        this.RaisePropertyChanged(nameof(RebuildDetail));
        this.RaisePropertyChanged(nameof(RebuildCurrentProjectText));
        this.RaisePropertyChanged(nameof(RebuildErrorText));
        this.RaisePropertyChanged(nameof(RebuildFailuresText));
        this.RaisePropertyChanged(nameof(RebuildSkippedText));
    }

    private async Task RebuildAsync()
    {
        if (Rebuilding) return;

        _rebuildStarting = true;
        RaiseRebuildState();
        try
        {
            EnsureRebuildStream();
            var snapshot = await _apiClient.StartCodebaseRebuildAsync(
                SelectedRootsOrNull(),
                string.Equals(RebuildMode, "full", StringComparison.OrdinalIgnoreCase));
            if (snapshot is null)
            {
                StatusError = "Rebuild failed to start.";
                return;
            }

            _rebuildJobId = snapshot.JobId;
            PersistUiState();
            ApplyRebuildProgress(snapshot);
            StartRebuildPolling();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to start the codebase rebuild");
            StatusError = $"Rebuild failed: {ex.Message}";
        }
        finally
        {
            _rebuildStarting = false;
            RaiseRebuildState();
        }
    }

    private void ApplyRebuildProgress(CodebaseRebuildProgressDto progress)
    {
        RebuildProgress = progress;
        if (progress.IsRunning)
        {
            _rebuildJobId = progress.JobId;
            return;
        }

        StopRebuildPolling();
        if (_rebuildJobId is not null)
        {
            _rebuildJobId = null;
            PersistUiState();
        }

        _ = LoadStatusAsync();
        _ = RunSearchAsync(silent: true);
    }

    private void StartRebuildPolling()
    {
        if (_rebuildPollTimer == null)
        {
            _rebuildPollTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
            _rebuildPollTimer.Tick += async (_, _) => await PollRebuildAsync();
        }

        _rebuildPollTimer.Start();
    }

    private void StopRebuildPolling() => _rebuildPollTimer?.Stop();

    private async Task PollRebuildAsync()
    {
        var jobId = RebuildProgress?.JobId;
        if (string.IsNullOrEmpty(jobId))
        {
            StopRebuildPolling();
            return;
        }

        try
        {
            var snapshot = await _apiClient.GetCodebaseRebuildAsync(jobId);
            if (snapshot is null)
            {
                StopRebuildPolling();
                return;
            }

            ApplyRebuildProgress(snapshot);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Rebuild poll failed; the next tick retries");
        }
    }

    /// <summary>
    /// After a restart the POST answer and the stream are gone, but the backend
    /// job keeps running: the saved job id finds it again.
    /// </summary>
    private async Task RestoreRebuildJobAsync()
    {
        var jobId = _restoredRebuildJobId;
        _restoredRebuildJobId = null;
        if (string.IsNullOrEmpty(jobId)) return;

        try
        {
            var snapshot = await _apiClient.GetCodebaseRebuildAsync(jobId);
            if (snapshot is null)
            {
                _rebuildJobId = null;
                PersistUiState();
                return;
            }

            if (!snapshot.IsRunning)
            {
                _rebuildJobId = null;
                PersistUiState();
                return;
            }

            EnsureRebuildStream();
            _rebuildJobId = snapshot.JobId;
            ApplyRebuildProgress(snapshot);
            StartRebuildPolling();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not re-attach to the running codebase rebuild");
        }
    }

    private void EnsureRebuildStream()
    {
        if (_rebuildStream is not null) return;
        _rebuildStream = new CodebaseRebuildStream(
            _address.Current,
            _loggerFactory.CreateLogger<CodebaseRebuildStream>());
        _rebuildStream.ProgressChanged += progress =>
            _uiDispatcher(() => ApplyRebuildProgress(progress));
        _rebuildStream.Start();
    }

    // ----- Loading --------------------------------------------------------

    /// <summary>First show loads everything; later shows refresh the live numbers.</summary>
    public async Task LoadAsync()
    {
        if (_loaded)
        {
            await RefreshAsync();
            return;
        }

        _loaded = true;
        await LoadWorkspacesAsync();
        await RestoreRebuildJobAsync();
        await LoadStatusAsync();
        await RunSearchAsync();
    }

    /// <summary>A codebase/runtimes event, or coming back to the page: reload from the backend.</summary>
    public async Task RefreshAsync()
    {
        await LoadWorkspacesAsync();
        await LoadStatusAsync();
        await RunSearchAsync(silent: true);
    }

    private async Task LoadWorkspacesAsync()
    {
        try
        {
            var runtimes = await _apiClient.GetAllCoordinatorRuntimesAsync();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var rows = new List<WorkspaceItem>();
            foreach (var runtime in runtimes)
            {
                if (!runtime.CodebaseEnabled) continue;
                var root = !string.IsNullOrWhiteSpace(runtime.WorkspaceRoot)
                    ? runtime.WorkspaceRoot
                    : runtime.HeadScopeRoot;
                if (string.IsNullOrWhiteSpace(root)) continue;
                if (string.Equals(root, "UserScope", StringComparison.OrdinalIgnoreCase)) continue;
                if (!seen.Add(root)) continue;
                rows.Add(new WorkspaceItem(root, runtime.DataDirectory, runtime.RepositoryRoot)
                {
                    IsAlive = runtime.IsAlive
                });
            }

            // Retain object identity so ticks survive refreshes, but refresh runtime metadata.
            var keep = rows.Select(row => row.Root).ToHashSet(StringComparer.OrdinalIgnoreCase);
            for (var i = Workspaces.Count - 1; i >= 0; i--)
            {
                if (!keep.Contains(Workspaces[i].Root)) Workspaces.RemoveAt(i);
            }

            var present = Workspaces.ToDictionary(workspace => workspace.Root, StringComparer.OrdinalIgnoreCase);
            foreach (var row in rows)
            {
                if (present.TryGetValue(row.Root, out var existing))
                {
                    existing.UpdateRuntime(row.DataDirectory, row.RepositoryRoot, row.IsAlive);
                    continue;
                }

                row.IsSelected = _allSelected;
                row.SelectionChanged += OnWorkspaceSelectionChanged;
                Workspaces.Add(row);
                present.Add(row.Root, row);
            }

            var trees = await LoadWorkspaceTreesCoreAsync();
            if (trees is not null) _trees = trees;
            await LoadWorkspaceExpansionAsync();
            RebuildWorkspaceNodes();
            this.RaisePropertyChanged(nameof(HasNoWorkspaces));

            // The saved tab selection applies once, after the rows exist; later
            // refreshes must follow the live checkboxes, not the saved state.
            if (!_workspacesLoadedOnce && _activeTab is not null)
            {
                _workspacesLoadedOnce = true;
                ApplyTabSelection(_activeTab);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to load codebase workspaces");
        }
    }

    private async Task LoadStatusAsync()
    {
        StatusLoading = true;
        StatusError = "";
        try
        {
            var status = await _apiClient.GetCodebaseStatusAsync(SelectedRootsOrNull());
            if (status is null)
            {
                StatusError = "Could not load codebase status.";
                return;
            }

            Status = status;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to load codebase status");
            StatusError = $"Status failed: {ex.Message}";
        }
        finally
        {
            StatusLoading = false;
        }
    }

    private async Task<WorkspaceTreesDto?> LoadWorkspaceTreesCoreAsync()
    {
        var group = WorkspaceGroupModes.ToWireValue((WorkspaceGroupMode)WorkspaceGroupMode);
        return await _apiClient.GetWorkspaceTreesAsync(group);
    }

    private async Task LoadWorkspaceTreesAsync()
    {
        _workspaceTreesCts?.Cancel();
        _workspaceTreesCts?.Dispose();
        var cts = new CancellationTokenSource();
        _workspaceTreesCts = cts;

        try
        {
            var group = WorkspaceGroupModes.ToWireValue((WorkspaceGroupMode)WorkspaceGroupMode);
            var trees = await _apiClient.GetWorkspaceTreesAsync(group, cancellationToken: cts.Token);
            if (cts.IsCancellationRequested || trees is null) return;
            _trees = trees;
            RebuildWorkspaceNodes();
        }
        catch (OperationCanceledException)
        {
            _logger.LogDebug("Workspace tree load superseded by a mode switch");
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to load the workspace tree");
        }
    }

    private async Task LoadWorkspaceExpansionAsync()
    {
        var expansion = await _apiClient.GetWorkspaceExpansionAsync();
        if (expansion is null) return;
        _workspaceExpansion.Replace(expansion.Expanded, expansion.Collapsed);
    }

    private async Task PersistWorkspaceExpansionAsync()
    {
        var (expanded, collapsed) = _workspaceExpansion.ToLists();
        await _apiClient.SetWorkspaceExpansionAsync(new WorkspaceExpansionDto(expanded, collapsed));
    }

    private void RebuildWorkspaceNodes()
    {
        _workspaceRoots = _trees is null
            ? []
            : WorkspaceTreeMapper.ToMemoryNodes(_trees.Nodes, LookupWorkspace);

        MemoryWorkspaceTree.ApplyExpansion(_workspaceRoots, _workspaceExpansion);
        MemoryWorkspaceTree.RefreshAggregates(_workspaceRoots);
        RebuildVisibleWorkspaces();
    }

    private void RebuildVisibleWorkspaces()
    {
        VisibleWorkspaces.Clear();
        foreach (var node in MemoryWorkspaceTree.FlattenVisible(_workspaceRoots))
        {
            VisibleWorkspaces.Add(node);
        }
    }

    private WorkspaceItem? LookupWorkspace(string root) =>
        Workspaces.FirstOrDefault(w => string.Equals(w.Root, root, StringComparison.OrdinalIgnoreCase));

    private static string WorkspaceName(string? root)
    {
        if (string.IsNullOrWhiteSpace(root)) return "\u2014";
        var trimmed = root.TrimEnd('\\', '/');
        var cut = Math.Max(trimmed.LastIndexOf('/'), trimmed.LastIndexOf('\\'));
        return cut < 0 ? trimmed : trimmed[(cut + 1)..];
    }

    public void Dispose()
    {
        FileViewer.RequestClose -= CloseFile;
        _debounceTimer?.Stop();
        _rebuildPollTimer?.Stop();
        _healthTimer?.Stop();
        _workspaceTreesCts?.Cancel();
        _workspaceTreesCts?.Dispose();
        _searchCts?.Cancel();
        _searchCts?.Dispose();
        _rebuildStream?.Dispose();
    }
}
