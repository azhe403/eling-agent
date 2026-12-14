using System;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Eling.Desktop.Models;
using Eling.Desktop.Services;
using Microsoft.Extensions.Logging;
using ReactiveUI;
using ReactiveUI.Reactive;

namespace Eling.Desktop.ViewModels;

public class MainViewModel : ViewModelBase, IDisposable
{
    private readonly BackendSupervisor _backendSupervisor;
    private readonly ElingApiClient _apiClient;
    private readonly ILogger<MainViewModel> _logger;
    private readonly ILoggerFactory _loggerFactory;
    private readonly DesktopSettingsStore? _settingsStore;
    private readonly WorkspaceExpansionState _workspaceExpansion = new();
    private List<MemoryWorkspaceNode> _workspaceRoots = [];
    private WorkspaceTreesDto? _trees;
    private SseClient? _sseClient;
    private NotificationStream? _notificationStream;
    private CancellationTokenSource? _cts;
    private CancellationTokenSource? _workspaceTreesCts;

    private string _statusText = "Starting...";
    private bool _isLoading;
    private bool _isConnected;
    private string _searchQuery = "";
    private string _selectedType = "All";
    private bool _allSelected = true;
    private string _tier = "all";
    private bool _globalIncluded = false;
    private string _sseStatus = "connecting";
    private bool _isSidebarCollapsed;
    private string _activeSection = "chat";
    private string _errorMessage = "";
    private bool _hasLoadedOnce = false;
    private int _totalInScope = 0;
    private int _matchingCount = 0;
    private HashSet<string>? _restoredWorkspaceRoots;
    private Avalonia.Threading.DispatcherTimer? _searchDebounceTimer;
    private Avalonia.Threading.DispatcherTimer? _errorDismissTimer;

    // Edit states
    private MemoryDto? _editingMemory;
    private string _editContent = "";
    private string _editType = "Note";
    private string _editStatus = "Active";
    private string _editTagInput = "";
    private CreateScopeOption? _selectedCreateScope;

    // Dialog states
    private MemoryDto? _deleteTarget;
    private MemoryDto? _promoteTarget;
    private bool _promoteAsMove;
    private MemoryDto? _copyTarget;
    private bool _copyAsMove;
    private string _copyProjectRoot = "";
    private WorkspaceItem? _copyTargetWorkspace;
    private bool _suppressWorkspaceReload;
    private bool _showCreateDialog;
    private string _createContent = "";
    private string _createType = "Note";
    private string _createTagInput = "";

    public string StatusText { get => _statusText; set => this.RaiseAndSetIfChanged(ref _statusText, value); }
    public event Action? OnWorkspaceRefreshRequested;

    private void NotifyWorkspaceSseRefresh()
    {
        OnWorkspaceRefreshRequested?.Invoke();
    }
    public bool IsLoading { get => _isLoading; set => this.RaiseAndSetIfChanged(ref _isLoading, value); }
    public bool IsConnected { get => _isConnected; set => this.RaiseAndSetIfChanged(ref _isConnected, value); }
    public string SseStatus { get => _sseStatus; set => this.RaiseAndSetIfChanged(ref _sseStatus, value); }

    public bool IsSidebarCollapsed
    {
        get => _isSidebarCollapsed;
        set
        {
            if (_isSidebarCollapsed == value) return;
            this.RaiseAndSetIfChanged(ref _isSidebarCollapsed, value);
            this.RaisePropertyChanged(nameof(SidebarWidth));
            this.RaisePropertyChanged(nameof(SidebarToggleGlyph));
            this.RaisePropertyChanged(nameof(SidebarToggleLabel));
            _settingsStore?.SetSidebarCollapsed(value);
        }
    }

    public double SidebarWidth => IsSidebarCollapsed ? 64 : 304;
    public string SidebarToggleGlyph => IsSidebarCollapsed ? "»" : "«";
    public string SidebarToggleLabel => IsSidebarCollapsed ? "Expand" : "Collapse";

    public string ActiveSection
    {
        get => _activeSection;
        set
        {
            if (_activeSection == value) return;
            this.RaiseAndSetIfChanged(ref _activeSection, value);
            this.RaisePropertyChanged(nameof(IsChatActive));
            this.RaisePropertyChanged(nameof(IsWorkspacesActive));
            this.RaisePropertyChanged(nameof(IsCodebaseActive));
            this.RaisePropertyChanged(nameof(IsMemoryActive));
            this.RaisePropertyChanged(nameof(IsApprovalsActive));
            this.RaisePropertyChanged(nameof(IsToolsActive));
            this.RaisePropertyChanged(nameof(IsSettingsActive));
            this.RaisePropertyChanged(nameof(ActiveSectionTitle));
        }
    }

    public string ActiveSectionTitle => ActiveSection switch
    {
        "chat" => "Chat",
        "workspaces" => "Workspaces",
        "codebase" => "Codebase",
        "memories" => "Memories",
        "approvals" => "Approvals",
        "tools" => "Tools",
        "settings" => "Settings",
        _ => "Eling",
    };

    public bool IsChatActive => ActiveSection == "chat";
    public bool IsWorkspacesActive => ActiveSection == "workspaces";
    public bool IsCodebaseActive => ActiveSection == "codebase";
    public bool IsMemoryActive => ActiveSection == "memories";
    public bool IsApprovalsActive => ActiveSection == "approvals";
    public bool IsToolsActive => ActiveSection == "tools";
    public bool IsSettingsActive => ActiveSection == "settings";

    public string SearchQuery
    {
        get => _searchQuery;
        set
        {
            this.RaiseAndSetIfChanged(ref _searchQuery, value);
            this.RaisePropertyChanged(nameof(EmptyStateText));
            ScheduleSearchDebounce();
        }
    }

    private void ScheduleSearchDebounce()
    {
        if (_searchDebounceTimer == null)
        {
            _searchDebounceTimer = new Avalonia.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
            _searchDebounceTimer.Tick += (_, _) =>
            {
                _searchDebounceTimer?.Stop();
                _ = LoadMemoriesAsync();
            };
        }
        _searchDebounceTimer.Stop();
        _searchDebounceTimer.Start();
    }

    public string SelectedType
    {
        get => _selectedType;
        set
        {
            this.RaiseAndSetIfChanged(ref _selectedType, value);
            this.RaisePropertyChanged(nameof(EmptyStateText));
            PersistMemoryUiState();
            _ = LoadMemoriesAsync();
        }
    }

    public string Tier
    {
        get => _tier;
        set
        {
            this.RaiseAndSetIfChanged(ref _tier, value);
            this.RaisePropertyChanged(nameof(EmptyStateText));
            PersistMemoryUiState();
            if (TierApplies) _ = LoadMemoriesAsync();
        }
    }

    public bool GlobalIncluded
    {
        get => _globalIncluded;
        set
        {
            this.RaiseAndSetIfChanged(ref _globalIncluded, value);
            this.RaisePropertyChanged(nameof(GlobalToggleText));
            this.RaisePropertyChanged(nameof(ScopeDisplay));
            this.RaisePropertyChanged(nameof(EmptyStateText));
            PersistMemoryUiState();
            _ = LoadMemoriesAsync();
        }
    }

    public string ErrorMessage { get => _errorMessage; set => this.RaiseAndSetIfChanged(ref _errorMessage, value); }
    public bool HasLoadedOnce { get => _hasLoadedOnce; set => this.RaiseAndSetIfChanged(ref _hasLoadedOnce, value); }
    public int TotalInScope { get => _totalInScope; set => this.RaiseAndSetIfChanged(ref _totalInScope, value); }
    public int MatchingCount { get => _matchingCount; set => this.RaiseAndSetIfChanged(ref _matchingCount, value); }

    public bool AllSelected
    {
        get => _allSelected;
        set
        {
            if (_allSelected == value) return;
            _logger.LogInformation("All workspaces switched to {Value} ({Count} workspaces)", value, Workspaces.Count);
            ApplyWorkspaceSelection(
                () => MemoryWorkspaceSelection.SetAll(Workspaces, value),
                value);
        }
    }

    public string AllWorkspacesBackground => AllSelected ? "#27272a" : "Transparent";

    public bool TierApplies => !AllSelected && SelectedWorkspaceCount == 1;

    // Edit properties
    public MemoryDto? EditingMemory { get => _editingMemory; set => this.RaiseAndSetIfChanged(ref _editingMemory, value); }
    public string EditContent { get => _editContent; set => this.RaiseAndSetIfChanged(ref _editContent, value); }
    public string EditType { get => _editType; set => this.RaiseAndSetIfChanged(ref _editType, value); }
    public string EditStatus { get => _editStatus; set => this.RaiseAndSetIfChanged(ref _editStatus, value); }
    public string EditTagInput { get => _editTagInput; set => this.RaiseAndSetIfChanged(ref _editTagInput, value); }
    public ObservableCollection<string> EditTagList { get; } = [];

    // Dialog properties
    public MemoryDto? DeleteTarget { get => _deleteTarget; set => this.RaiseAndSetIfChanged(ref _deleteTarget, value); }
    public MemoryDto? PromoteTarget { get => _promoteTarget; set => this.RaiseAndSetIfChanged(ref _promoteTarget, value); }
    public bool PromoteAsMove { get => _promoteAsMove; set => this.RaiseAndSetIfChanged(ref _promoteAsMove, value); }
    public MemoryDto? CopyTarget { get => _copyTarget; set => this.RaiseAndSetIfChanged(ref _copyTarget, value); }
    public bool CopyAsMove { get => _copyAsMove; set => this.RaiseAndSetIfChanged(ref _copyAsMove, value); }
    public string CopyProjectRoot { get => _copyProjectRoot; set => this.RaiseAndSetIfChanged(ref _copyProjectRoot, value); }
    public WorkspaceItem? CopyTargetWorkspace
    {
        get => _copyTargetWorkspace;
        set
        {
            this.RaiseAndSetIfChanged(ref _copyTargetWorkspace, value);
            CopyProjectRoot = value?.Root ?? "";
        }
    }    public bool ShowCreateDialog { get => _showCreateDialog; set => this.RaiseAndSetIfChanged(ref _showCreateDialog, value); }
    public string CreateContent { get => _createContent; set => this.RaiseAndSetIfChanged(ref _createContent, value); }
    public string CreateType { get => _createType; set => this.RaiseAndSetIfChanged(ref _createType, value); }
    public string CreateTagInput { get => _createTagInput; set => this.RaiseAndSetIfChanged(ref _createTagInput, value); }
    public ObservableCollection<string> CreateTagList { get; } = [];
    public ObservableCollection<CreateScopeOption> CreateScopeOptions { get; } = [];
    public CreateScopeOption? SelectedCreateScope
    {
        get => _selectedCreateScope;
        set => this.RaiseAndSetIfChanged(ref _selectedCreateScope, value);
    }

    public int TotalMemoriesCount => TotalInScope;
    public int FilteredMemoriesCount => MatchingCount;
    public string MemoryCountStatus => $"Showing {MatchingCount} of {TotalInScope} memories";
    public string ScopeDisplay => AllSelected
        ? "All workspaces"
        : (SelectedWorkspaceCount == 0
            ? "Global"
            : string.Join(", ", SelectedWorkspaces.Select(w => w.Name)));
    public bool IsEmpty => HasLoadedOnce && !IsLoading && FilteredMemories.Count == 0;

    public string EmptyStateText => HasActiveFilters
        ? "No memories match this filter."
        : "No memories found.";

    private bool HasActiveFilters =>
        !AllSelected ||
        GlobalIncluded ||
        !string.Equals(SelectedType, "All", StringComparison.OrdinalIgnoreCase) ||
        !string.Equals(Tier, "all", StringComparison.OrdinalIgnoreCase) ||
        !string.IsNullOrWhiteSpace(SearchQuery);
    public string GlobalToggleText => GlobalIncluded ? "✓ Global" : "🌐 Global";
    public string ConnectionDetails => IsConnected ? $"{_backendSupervisor.BaseUrl} (Port: {_backendSupervisor.ActivePort})" : "Disconnected";

    public ObservableCollection<MemoryDto> Memories { get; } = [];
    public ObservableCollection<MemoryDto> FilteredMemories { get; } = [];
    /// <summary>Registered workspaces (live + remembered) shown in the memory sidebar,
    /// mirroring the dashboard's <c>/api/coordinator/runtimes?includeRegistered=true</c> rows.</summary>
    public ObservableCollection<WorkspaceItem> Workspaces { get; } = [];
    public ObservableCollection<MemoryWorkspaceNode> VisibleWorkspaces { get; } = [];
    public bool HasNoWorkspaces => Workspaces.Count == 0;

    public ReactiveCommand<string, System.Reactive.Unit> SetWorkspaceGroupModeCommand { get; }
    public ReactiveCommand<MemoryWorkspaceNode, System.Reactive.Unit> ToggleWorkspaceGroupCommand { get; }
    public ReactiveCommand<MemoryWorkspaceNode, System.Reactive.Unit> ToggleWorkspaceExpansionCommand { get; }

    private int _workspaceGroupMode = (int)Eling.Core.Workspaces.WorkspaceGroupMode.Repo;
    public int WorkspaceGroupMode
    {
        get => _workspaceGroupMode;
        set
        {
            if (value < (int)Eling.Core.Workspaces.WorkspaceGroupMode.Flat || value > (int)Eling.Core.Workspaces.WorkspaceGroupMode.Folder) return;
            if (_workspaceGroupMode == value) return;
            this.RaiseAndSetIfChanged(ref _workspaceGroupMode, value);
            _settingsStore?.SetWorkspaceGroupMode((Eling.Core.Workspaces.WorkspaceGroupMode)value);
            _ = LoadWorkspaceTreesAsync();
        }
    }

    /// <summary>Workspaces the user ticked in the sidebar. Empty means "Global only"
    /// while <see cref="AllSelected"/> covers the aggregate view.</summary>
    public IReadOnlyList<WorkspaceItem> SelectedWorkspaces => Workspaces.Where(w => w.IsSelected).ToList();

    public int SelectedWorkspaceCount => Workspaces.Count(w => w.IsSelected);

    public string[] TypeOptions { get; } = ["Fact", "Preference", "Decision", "Lesson", "Note"];
    public string[] StatusOptions { get; } = ["Active", "Superseded", "Archived"];

    // Commands
    public ReactiveCommand<System.Reactive.Unit, System.Reactive.Unit> RefreshCommand { get; }
    public ReactiveCommand<System.Reactive.Unit, System.Reactive.Unit> ToggleSidebarCommand { get; }
    public ReactiveCommand<System.Reactive.Unit, System.Reactive.Unit> ClearSearchCommand { get; }
    public ReactiveCommand<string, System.Reactive.Unit> SelectTypeCommand { get; }
    public ReactiveCommand<string, System.Reactive.Unit> TierCommand { get; }
    public ReactiveCommand<System.Reactive.Unit, System.Reactive.Unit> ToggleGlobalCommand { get; }
    public ReactiveCommand<string, System.Reactive.Unit> ToggleRootCommand { get; }
    public ReactiveCommand<WorkspaceItem, System.Reactive.Unit> SelectOnlyWorkspaceCommand { get; }
    public ReactiveCommand<System.Reactive.Unit, System.Reactive.Unit> SelectAllCommand { get; }

    public ReactiveCommand<System.Reactive.Unit, System.Reactive.Unit> CreateMemoryCommand { get; }
    public ReactiveCommand<System.Reactive.Unit, System.Reactive.Unit> SaveCreateCommand { get; }
    public ReactiveCommand<System.Reactive.Unit, System.Reactive.Unit> CancelCreateCommand { get; }

    public ReactiveCommand<MemoryDto, System.Reactive.Unit> StartEditCommand { get; }
    public ReactiveCommand<System.Reactive.Unit, System.Reactive.Unit> SaveEditCommand { get; }
    public ReactiveCommand<System.Reactive.Unit, System.Reactive.Unit> CancelEditCommand { get; }

    public ReactiveCommand<MemoryDto, System.Reactive.Unit> PromptDeleteCommand { get; }
    public ReactiveCommand<System.Reactive.Unit, System.Reactive.Unit> ConfirmDeleteCommand { get; }
    public ReactiveCommand<System.Reactive.Unit, System.Reactive.Unit> CancelDeleteCommand { get; }

    public ReactiveCommand<MemoryDto, System.Reactive.Unit> PromptPromoteCommand { get; }
    public ReactiveCommand<System.Reactive.Unit, System.Reactive.Unit> ConfirmPromoteCommand { get; }
    public ReactiveCommand<System.Reactive.Unit, System.Reactive.Unit> CancelPromoteCommand { get; }

    public ReactiveCommand<MemoryDto, System.Reactive.Unit> PromptCopyCommand { get; }
    public ReactiveCommand<System.Reactive.Unit, System.Reactive.Unit> ConfirmCopyCommand { get; }
    public ReactiveCommand<System.Reactive.Unit, System.Reactive.Unit> CancelCopyCommand { get; }

    public ReactiveCommand<MemoryDto, System.Reactive.Unit> MoveTierCommand { get; }

    public ReactiveCommand<System.Reactive.Unit, System.Reactive.Unit> AddEditTagCommand { get; }
    public ReactiveCommand<string, System.Reactive.Unit> RemoveEditTagCommand { get; }
    public ReactiveCommand<System.Reactive.Unit, System.Reactive.Unit> AddCreateTagCommand { get; }
    public ReactiveCommand<string, System.Reactive.Unit> RemoveCreateTagCommand { get; }

    public NotificationCenterViewModel NotificationCenter { get; }

    public MainViewModel(
        BackendSupervisor backendSupervisor,
        ElingApiClient apiClient,
        ILogger<MainViewModel> logger,
        ILoggerFactory loggerFactory,
        DesktopSettingsStore? settingsStore = null)
    {
        _backendSupervisor = backendSupervisor;
        _apiClient = apiClient;
        _logger = logger;
        _loggerFactory = loggerFactory;
        _settingsStore = settingsStore;
        NotificationCenter = new NotificationCenterViewModel(apiClient);
        _workspaceGroupMode = (int)(_settingsStore?.GetWorkspaceGroupMode() ?? Eling.Core.Workspaces.WorkspaceGroupMode.Repo);
        _isSidebarCollapsed = _settingsStore?.GetSidebarCollapsed() ?? false;
        RestoreMemoryUiState();
        RebuildCreateScopeOptions();

        RefreshCommand = ReactiveCommand.CreateFromTask(() => LoadMemoriesAsync());
        ToggleSidebarCommand = ReactiveCommand.Create(() => { IsSidebarCollapsed = !IsSidebarCollapsed; });
        ClearSearchCommand = ReactiveCommand.Create(() => { SearchQuery = ""; });
        SelectTypeCommand = ReactiveCommand.Create<string>(type => { SelectedType = type ?? "All"; });
        TierCommand = ReactiveCommand.Create<string>(tier => { Tier = tier ?? "all"; });
        ToggleGlobalCommand = ReactiveCommand.Create(() => { GlobalIncluded = !GlobalIncluded; });
        ToggleRootCommand = ReactiveCommand.Create<string>(root =>
        {
            if (string.IsNullOrWhiteSpace(root)) return;
            var item = Workspaces.FirstOrDefault(w => string.Equals(w.Root, root, StringComparison.OrdinalIgnoreCase));
            if (item is null) return;
            item.IsSelected = !item.IsSelected;
        });
        SelectAllCommand = ReactiveCommand.Create(() => { AllSelected = true; });
        SetWorkspaceGroupModeCommand = ReactiveCommand.Create<string>(mode =>
        {
            if (int.TryParse(mode, out var parsed)) WorkspaceGroupMode = parsed;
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

        // The name selects one workspace; its checkbox toggles the whole node group.
        SelectOnlyWorkspaceCommand = ReactiveCommand.Create<WorkspaceItem>(item =>
        {
            if (item is null) return;
            ApplyWorkspaceSelection(
                () => MemoryWorkspaceSelection.SelectOnly(Workspaces, item),
                false);
        });

        CreateMemoryCommand = ReactiveCommand.Create(() => { ShowCreateDialog = true; });
        SaveCreateCommand = ReactiveCommand.CreateFromTask(() => CreateMemoryAsync());
        CancelCreateCommand = ReactiveCommand.Create(() =>
        {
            ShowCreateDialog = false;
            CreateTagInput = "";
            CreateTagList.Clear();
        });
        AddCreateTagCommand = ReactiveCommand.Create(AddCreateTag);
        RemoveCreateTagCommand = ReactiveCommand.Create<string>(tag =>
        {
            if (tag is not null) CreateTagList.Remove(tag);
        });

        StartEditCommand = ReactiveCommand.Create<MemoryDto>(m =>
        {
            if (m == null) return;
            StartEdit(m);
        });
        SaveEditCommand = ReactiveCommand.CreateFromTask(() => SaveEditAsync());
        CancelEditCommand = ReactiveCommand.Create(() =>
        {
            EditingMemory = null;
            EditTagInput = "";
            EditTagList.Clear();
        });
        AddEditTagCommand = ReactiveCommand.Create(AddEditTag);
        RemoveEditTagCommand = ReactiveCommand.Create<string>(tag =>
        {
            if (tag is not null) EditTagList.Remove(tag);
        });

        PromptDeleteCommand = ReactiveCommand.Create<MemoryDto>(m => { DeleteTarget = m; });
        ConfirmDeleteCommand = ReactiveCommand.CreateFromTask(() => DeleteMemoryAsync());
        CancelDeleteCommand = ReactiveCommand.Create(() => { DeleteTarget = null; });

        PromptPromoteCommand = ReactiveCommand.Create<MemoryDto>(m =>
        {
            if (m == null) return;
            PromoteTarget = m;
            PromoteAsMove = false;
        });
        ConfirmPromoteCommand = ReactiveCommand.CreateFromTask(() => PromoteToGlobalAsync());
        CancelPromoteCommand = ReactiveCommand.Create(() => { PromoteTarget = null; });

        PromptCopyCommand = ReactiveCommand.Create<MemoryDto>(m =>
        {
            if (m == null) return;
            CopyTarget = m;
            CopyAsMove = false;
            CopyTargetWorkspace = Workspaces.FirstOrDefault();
        });
        ConfirmCopyCommand = ReactiveCommand.CreateFromTask(() => CopyToProjectAsync());
        CancelCopyCommand = ReactiveCommand.Create(() => { CopyTarget = null; });

        MoveTierCommand = ReactiveCommand.CreateFromTask<MemoryDto>(async m =>
        {
            if (m == null) return;
            var target = m.IsLocalScope ? "project" : "project-local";
            var ok = await _apiClient.MoveMemoryTierAsync(
                m.Id, m.Scope ?? "all", m.Project?.Root ?? "", target);
            if (ok) await LoadMemoriesAsync();
        });
    }

    public async Task InitializeAsync()
    {
        try
        {
            _logger.LogInformation("Initializing desktop UI...");
            StatusText = "Connecting to backend...";
            var baseUrl = await _backendSupervisor.EnsureBackendRunningAsync();
            IsConnected = true;
            StatusText = $"Connected to {baseUrl}";
            _logger.LogInformation("Connected to backend at {Url}", baseUrl);

            _sseClient = new SseClient(baseUrl, _loggerFactory.CreateLogger<SseClient>());
            _sseClient.OnMemoryChanged += () => Avalonia.Threading.Dispatcher.UIThread.Post(() => _ = LoadMemoriesAsync());
            _sseClient.OnRuntimesChanged += () => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                _ = LoadWorkspacesAsync();
                NotifyWorkspaceSseRefresh();
            });
            _sseClient.OnCodebaseChanged += () => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                NotifyWorkspaceSseRefresh();
            });
            _sseClient.OnStatusChanged += status => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                SseStatus = status;
                this.RaisePropertyChanged(nameof(ConnectionDetails));
            });
            _sseClient.Start();

            _notificationStream = new NotificationStream(baseUrl, _loggerFactory.CreateLogger<NotificationStream>());
            _notificationStream.SnapshotReceived += snapshot =>
                Avalonia.Threading.Dispatcher.UIThread.Post(() => NotificationCenter.ApplySnapshot(snapshot));
            _notificationStream.Start();

            await LoadWorkspacesAsync();
            await LoadMemoriesAsync();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to initialize");
            StatusText = $"Backend error: {ex.Message}";
            IsConnected = false;
        }
    }

    public async Task LoadMemoriesAsync()
    {
        IsLoading = true;
        _cts?.Cancel();
        _cts = new CancellationTokenSource();

        try
        {
            _logger.LogInformation("Loading memories (all={All}, roots={Roots}, global={Global}, type={Type}, tier={Tier})...", AllSelected, string.Join(",", SelectedWorkspaces.Select(w => w.Root)), GlobalIncluded, SelectedType, Tier);
            var roots = AllSelected ? null : SelectedWorkspaces.Select(w => w.Root).ToList();
            var result = await _apiClient.GetMemoriesAsync(
                AllSelected,
                roots,
                GlobalIncluded,
                type: SelectedType,
                q: SearchQuery,
                tier: TierApplies ? Tier : null,
                cancellationToken: _cts.Token);

            Memories.Clear();
            FilteredMemories.Clear();
            if (result != null)
            {
                foreach (var memory in result.Items)
                {
                    Memories.Add(memory);
                    FilteredMemories.Add(memory);
                }
                TotalInScope = result.Metadata.Total;
                MatchingCount = result.Metadata.Matching;
            }
            else
            {
                TotalInScope = 0;
                MatchingCount = 0;
            }

            HasLoadedOnce = true;
            ErrorMessage = "";
            this.RaisePropertyChanged(nameof(IsEmpty));
            StatusText = IsConnected ? $"Connected | {MatchingCount} of {TotalInScope} memories" : StatusText;
            _logger.LogInformation("Loaded {Count} memories", FilteredMemories.Count);

            this.RaisePropertyChanged(nameof(TotalMemoriesCount));
            this.RaisePropertyChanged(nameof(FilteredMemoriesCount));
            this.RaisePropertyChanged(nameof(MemoryCountStatus));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to load memories");
            ErrorMessage = ex.Message;
            ScheduleErrorDismiss();
            this.RaisePropertyChanged(nameof(IsEmpty));
            StatusText = $"Load failed: {ex.Message}";
        }
        finally
        {
            IsLoading = false;
            this.RaisePropertyChanged(nameof(IsEmpty));
        }
    }

    private void ScheduleErrorDismiss()
    {
        if (_errorDismissTimer == null)
        {
            _errorDismissTimer = new Avalonia.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
            _errorDismissTimer.Tick += (_, _) =>
            {
                _errorDismissTimer?.Stop();
                ErrorMessage = "";
            };
        }
        _errorDismissTimer.Stop();
        _errorDismissTimer.Start();
    }

    /// <summary>
    /// Restores the last memory-page selection (scope, type, tier, global) so a
    /// restart lands on the view the user left, like the dashboard's URL state.
    /// The free-text search is deliberately not restored: a stale query would
    /// silently hide memories on the next launch.
    /// </summary>
    private void RestoreMemoryUiState()
    {
        if (_settingsStore?.GetMemoryUiState() is not { } state) return;

        _selectedType = string.IsNullOrWhiteSpace(state.SelectedType) ? "All" : state.SelectedType;
        _tier = string.IsNullOrWhiteSpace(state.Tier) ? "all" : state.Tier;
        _globalIncluded = state.GlobalIncluded;
        _allSelected = state.AllSelected;
        _restoredWorkspaceRoots = !state.AllSelected && state.SelectedRoots.Length > 0
            ? new HashSet<string>(state.SelectedRoots, StringComparer.OrdinalIgnoreCase)
            : null;
    }

    private void PersistMemoryUiState()
    {
        _settingsStore?.SetMemoryUiState(new DesktopSettingsStore.MemoryUiState(
            AllSelected,
            AllSelected ? [] : SelectedWorkspaces.Select(workspace => workspace.Root).ToArray(),
            SelectedType,
            Tier,
            GlobalIncluded));
    }

    private void AddEditTag()
    {
        var tag = EditTagInput.Trim().ToLowerInvariant();
        EditTagInput = "";
        if (tag.Length == 0 || EditTagList.Contains(tag)) return;
        EditTagList.Add(tag);
    }

    private void AddCreateTag()
    {
        var tag = CreateTagInput.Trim().ToLowerInvariant();
        CreateTagInput = "";
        if (tag.Length == 0 || CreateTagList.Contains(tag)) return;
        CreateTagList.Add(tag);
    }

    /// <summary>
    /// The create dialog's scope choices: one per registered workspace (the
    /// dashboard's runtime list) plus Global, or Current Project when none is
    /// registered. A previous choice survives a rebuild while it still exists.
    /// </summary>
    private void RebuildCreateScopeOptions()
    {
        var previous = SelectedCreateScope?.ApiScope;
        CreateScopeOptions.Clear();
        if (Workspaces.Count > 0)
        {
            foreach (var workspace in Workspaces)
            {
                CreateScopeOptions.Add(new CreateScopeOption(
                    $"📁 {workspace.Name} ({workspace.Root})", workspace.Root));
            }
        }
        else
        {
            CreateScopeOptions.Add(new CreateScopeOption("📁 Current Project", "all"));
        }

        CreateScopeOptions.Add(new CreateScopeOption("🌐 Global Scope", "global"));
        SelectedCreateScope = CreateScopeOptions.FirstOrDefault(option => option.ApiScope == previous)
            ?? CreateScopeOptions[0];
    }

    /// <summary>
    /// Loads the workspace list for the memory sidebar. Uses registered runtimes
    /// (live + remembered) so scopes stay listed after their process exits, and
    /// shapes them exactly like the dashboard: workspace root, skipping
    /// codebase-disabled runtimes and the "UserScope" sentinel, deduped
    /// case-insensitively.
    /// </summary>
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

                row.IsSelected = _restoredWorkspaceRoots is null
                    ? _allSelected
                    : _restoredWorkspaceRoots.Contains(row.Root);
                row.SelectionChanged += OnWorkspaceSelectionChanged;
                Workspaces.Add(row);
                present.Add(row.Root, row);
            }

            var trees = await LoadWorkspaceTreesCoreAsync();
            if (trees is not null) _trees = trees;

            await LoadWorkspaceExpansionAsync();

            RebuildWorkspaceNodes();
            // The saved selection was applied to the rows above; later reloads
            // (SSE refreshes) must follow the live selection, not the saved one.
            _restoredWorkspaceRoots = null;
            RebuildCreateScopeOptions();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to load workspaces");
        }
    }

    /// <summary>
    /// Loads the tree for the current mode. Every mode switch is a fresh
    /// request, so the rendered tree is always the server's current answer.
    /// </summary>
    private async Task<WorkspaceTreesDto?> LoadWorkspaceTreesCoreAsync()
    {
        var group = Eling.Core.Workspaces.WorkspaceGroupModes.ToWireValue((Eling.Core.Workspaces.WorkspaceGroupMode)WorkspaceGroupMode);
        return await _apiClient.GetWorkspaceTreesAsync(group);
    }

    /// <summary>
    /// Reads the workspace tree's open/closed shape from the shared backend
    /// store, so the desktop and the dashboard show the same tree. A failed
    /// read keeps the shape already in memory — the tree falls back to its
    /// defaults rather than pretending the user closed everything.
    /// </summary>
    private async Task LoadWorkspaceExpansionAsync()
    {
        var expansion = await _apiClient.GetWorkspaceExpansionAsync();
        if (expansion is null) return;

        _workspaceExpansion.Replace(expansion.Expanded, expansion.Collapsed);
    }

    /// <summary>
    /// Writes the workspace tree's open/closed shape to the shared backend
    /// store, so the dashboard picks the same shape up.
    /// </summary>
    private async Task PersistWorkspaceExpansionAsync()
    {
        var (expanded, collapsed) = _workspaceExpansion.ToLists();
        await _apiClient.SetWorkspaceExpansionAsync(
            new WorkspaceExpansionDto(expanded, collapsed));
    }

    private WorkspaceItem? LookupWorkspace(string root)
    {
        return Workspaces.FirstOrDefault(w => string.Equals(w.Root, root, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Loads the tree for the current mode. A mode switch is always a fresh
    /// request; the previous request is cancelled so a slow answer for the old
    /// mode can never replace the new one.
    /// </summary>
    private async Task LoadWorkspaceTreesAsync()
    {
        _workspaceTreesCts?.Cancel();
        _workspaceTreesCts?.Dispose();
        var cts = new CancellationTokenSource();
        _workspaceTreesCts = cts;

        try
        {
            var group = Eling.Core.Workspaces.WorkspaceGroupModes.ToWireValue((Eling.Core.Workspaces.WorkspaceGroupMode)WorkspaceGroupMode);
            var trees = await _apiClient.GetWorkspaceTreesAsync(group, cancellationToken: cts.Token);
            if (cts.IsCancellationRequested || trees is null) return;
            _trees = trees;
            RebuildWorkspaceNodes();
        }
        catch (OperationCanceledException)
        {
            // A newer mode switch superseded this request.
            _logger.LogDebug("Workspace tree load superseded by a mode switch");
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to load the workspace tree");
        }
    }

    private void RebuildWorkspaceNodes()
    {
        _workspaceRoots = _trees is null
            ? []
            : WorkspaceTreeMapper.ToMemoryNodes(_trees.Nodes, LookupWorkspace);

        MemoryWorkspaceTree.ApplyExpansion(_workspaceRoots, _workspaceExpansion);
        MemoryWorkspaceTree.RefreshAggregates(_workspaceRoots);

        RebuildVisibleWorkspaces();
        this.RaisePropertyChanged(nameof(HasNoWorkspaces));
    }

    private void RebuildVisibleWorkspaces()
    {
        VisibleWorkspaces.Clear();
        foreach (var node in MemoryWorkspaceTree.FlattenVisible(_workspaceRoots))
            VisibleWorkspaces.Add(node);
    }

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
        if (!_suppressWorkspaceReload) NotifyWorkspaceSelectionChanged();
    }

    private void NotifyWorkspaceSelectionChanged(bool? allSelected = null)
    {
        var nextAll = allSelected ?? (Workspaces.Count > 0 && Workspaces.All(workspace => workspace.IsSelected));
        if (_allSelected != nextAll)
        {
            _allSelected = nextAll;
            this.RaisePropertyChanged(nameof(AllSelected));
        }

        this.RaisePropertyChanged(nameof(AllWorkspacesBackground));
        this.RaisePropertyChanged(nameof(TierApplies));
        this.RaisePropertyChanged(nameof(ScopeDisplay));
        this.RaisePropertyChanged(nameof(SelectedWorkspaceCount));
        this.RaisePropertyChanged(nameof(EmptyStateText));
        PersistMemoryUiState();
        MemoryWorkspaceTree.RefreshAggregates(_workspaceRoots);
        _ = LoadMemoriesAsync();
    }

    private async Task CreateMemoryAsync()
    {
        if (string.IsNullOrWhiteSpace(CreateContent)) return;
        try
        {
            var tags = CreateTagList.ToList();
            var apiScope = SelectedCreateScope?.ApiScope ?? "all";
            var result = await _apiClient.CreateMemoryAsync(CreateContent.Trim(), CreateType, tags, apiScope);
            if (result != null)
            {
                await LoadMemoriesAsync();
                ShowCreateDialog = false;
                CreateContent = "";
                CreateType = "Note";
                CreateTagInput = "";
                CreateTagList.Clear();
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to create memory");
        }
    }

    private async Task SaveEditAsync()
    {
        if (EditingMemory == null) return;
        try
        {
            var tags = EditTagList.ToList();
            var result = await _apiClient.UpdateMemoryAsync(
                EditingMemory.Id, EditContent, EditType, EditStatus,
                EditingMemory.Scope ?? "all",
                EditingMemory.Project?.Root,
                EditingMemory.IsLocalScope ? "project-local" : null,
                tags);

            if (result != null)
            {
                await LoadMemoriesAsync();
                EditingMemory = null;
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to update memory");
        }
    }

    private async Task DeleteMemoryAsync()
    {
        if (DeleteTarget == null) return;
        try
        {
            if (await _apiClient.DeleteMemoryAsync(DeleteTarget.Id, DeleteTarget.Scope ?? "all", DeleteTarget.Project?.Root, DeleteTarget.IsLocalScope ? "project-local" : null))
            {
                await LoadMemoriesAsync();
                DeleteTarget = null;
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to delete memory");
        }
    }

    private async Task PromoteToGlobalAsync()
    {
        if (PromoteTarget == null) return;
        try
        {
            var projectRoot = PromoteTarget.Project?.Root ?? "";
            if (await _apiClient.PromoteToGlobalAsync(PromoteTarget.Id, projectRoot, PromoteAsMove))
            {
                await LoadMemoriesAsync();
                PromoteTarget = null;
                PromoteAsMove = false;
                StatusText = "Memory promoted to global";
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to promote memory");
            StatusText = $"Promote failed: {ex.Message}";
        }
    }

    private async Task CopyToProjectAsync()
    {
        if (CopyTarget == null || string.IsNullOrEmpty(CopyProjectRoot)) return;
        try
        {
            if (await _apiClient.CopyToProjectAsync(CopyTarget.Id, CopyTarget.Scope ?? "global", CopyTarget.Project?.Root, CopyProjectRoot, CopyAsMove))
            {
                await LoadMemoriesAsync();
                CopyTarget = null;
                CopyAsMove = false;
                CopyProjectRoot = "";
                StatusText = "Memory copied to project";
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to copy memory");
            StatusText = $"Copy failed: {ex.Message}";
        }
    }

    public void StartEdit(MemoryDto memory)
    {
        EditingMemory = memory;
        EditContent = memory.Content;
        EditType = memory.Type;
        EditStatus = memory.Status;
        EditTagInput = "";
        EditTagList.Clear();
        foreach (var tag in memory.Tags ?? []) EditTagList.Add(tag);
    }

    public void Dispose()
    {
        try { _cts?.Cancel(); } catch (ObjectDisposedException ex) { _logger.LogDebug(ex, "Cancellation source already disposed during shutdown"); }
        try { _cts?.Dispose(); } catch (ObjectDisposedException ex) { _logger.LogDebug(ex, "Cancellation source already disposed during shutdown"); }
        _sseClient?.Dispose();
        _notificationStream?.Dispose();
        _backendSupervisor.Dispose();
    }
}
