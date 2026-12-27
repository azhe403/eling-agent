using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Eling.Desktop.Models;
using Eling.Desktop.Services;
using Microsoft.Extensions.Logging;
using ReactiveUI;
using ReactiveUI.Reactive;

namespace Eling.Desktop.ViewModels;

/// <summary>
/// The Memories page for one instance: the memory list, the workspace scope
/// tree, the filters and search, and the create/edit/delete/promote/copy
/// dialogs. Extracted from the shell so every instance gets its own page state.
/// </summary>
public class MemoryViewModel : ViewModelBase, IDisposable
{
    private readonly ElingApiClient _apiClient;
    private readonly ElingInstance _instance;
    private readonly DesktopSettingsStore _settingsStore;
    private readonly ILogger<MemoryViewModel> _logger;
    private CancellationTokenSource? _cts;

    private string _statusText = "";
    private bool _isConnected = true;
    private bool _isLoading;
    private string _searchQuery = "";
    private string _selectedType = "All";
    private string _tier = "all";
    private bool _globalIncluded = false;
    private string _errorMessage = "";
    private bool _hasLoadedOnce = false;
    private int _totalInScope = 0;
    private int _matchingCount = 0;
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
    private WorkspaceOption? _copyTargetWorkspace;
    private IReadOnlyList<WorkspaceOption> _copyTargets = [];
    private bool _showCreateDialog;
    private string _createContent = "";
    private string _createType = "Note";
    private string _createTagInput = "";

    public MemoryViewModel(
        ElingApiClient apiClient,
        ElingInstance instance,
        DesktopSettingsStore settingsStore,
        ILogger<MemoryViewModel> logger,
        ILoggerFactory loggerFactory)
    {
        _apiClient = apiClient;
        _instance = instance;
        _settingsStore = settingsStore;
        _logger = logger;

        Scope = new WorkspaceScopeViewModel(apiClient, instance, settingsStore, logger);
        RestoreMemoryUiState();
        Scope.SelectionChanged += OnScopeChanged;
        RebuildCreateScopeOptions();

        RefreshCommand = ReactiveCommand.CreateFromTask(() => LoadMemoriesAsync());
        ClearSearchCommand = ReactiveCommand.Create(() => { SearchQuery = ""; });
        SelectTypeCommand = ReactiveCommand.Create<string>(type => { SelectedType = type ?? "All"; });
        TierCommand = ReactiveCommand.Create<string>(tier => { Tier = tier ?? "all"; });
        ToggleGlobalCommand = ReactiveCommand.Create(() => { GlobalIncluded = !GlobalIncluded; });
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
            CopyTargets = [.. Scope.Workspaces.Select(workspace => new WorkspaceOption(workspace.Root, workspace.Name))];
            CopyTargetWorkspace = CopyTargets.FirstOrDefault();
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

    /// <summary>The shell status line (the window footer shows it) for this page's loads.</summary>
    public string StatusText { get => _statusText; set => this.RaiseAndSetIfChanged(ref _statusText, value); }

    /// <summary>Set by the shell when this instance becomes active; gates the "Connected" status line.</summary>
    public bool IsConnected { get => _isConnected; set => _isConnected = value; }

    public bool IsLoading { get => _isLoading; set => this.RaiseAndSetIfChanged(ref _isLoading, value); }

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

    public bool TierApplies => !Scope.IsAllSelected && Scope.Selected.Count == 1;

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
    /// <summary>The workspaces a memory can be copied to, as they were when the dialog opened.</summary>
    public IReadOnlyList<WorkspaceOption> CopyTargets { get => _copyTargets; private set => this.RaiseAndSetIfChanged(ref _copyTargets, value); }

    public WorkspaceOption? CopyTargetWorkspace
    {
        get => _copyTargetWorkspace;
        set
        {
            this.RaiseAndSetIfChanged(ref _copyTargetWorkspace, value);
            CopyProjectRoot = value?.Root ?? "";
        }
    }
    public bool ShowCreateDialog { get => _showCreateDialog; set => this.RaiseAndSetIfChanged(ref _showCreateDialog, value); }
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
    public string ScopeDisplay => Scope.IsAllSelected
        ? "All workspaces"
        : (Scope.Selected.Count == 0
            ? "Global"
            : string.Join(", ", Scope.Selected.Select(w => w.Name)));
    public bool IsEmpty => HasLoadedOnce && !IsLoading && FilteredMemories.Count == 0;

    public string EmptyStateText => HasActiveFilters
        ? "No memories match this filter."
        : "No memories found.";

    private bool HasActiveFilters =>
        !Scope.IsAllSelected ||
        GlobalIncluded ||
        !string.Equals(SelectedType, "All", StringComparison.OrdinalIgnoreCase) ||
        !string.Equals(Tier, "all", StringComparison.OrdinalIgnoreCase) ||
        !string.IsNullOrWhiteSpace(SearchQuery);
    public string GlobalToggleText => GlobalIncluded ? "✓ Global" : "🌐 Global";

    public ObservableCollection<MemoryDto> Memories { get; } = [];
    public ObservableCollection<MemoryDto> FilteredMemories { get; } = [];
    /// <summary>The workspaces to list memories of. Nothing ticked means only the global ones.</summary>
    public WorkspaceScopeViewModel Scope { get; }

    public ReactiveCommand<System.Reactive.Unit, System.Reactive.Unit> RefreshCommand { get; }
    public ReactiveCommand<System.Reactive.Unit, System.Reactive.Unit> ClearSearchCommand { get; }
    public ReactiveCommand<string, System.Reactive.Unit> SelectTypeCommand { get; }
    public ReactiveCommand<string, System.Reactive.Unit> TierCommand { get; }
    public ReactiveCommand<System.Reactive.Unit, System.Reactive.Unit> ToggleGlobalCommand { get; }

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


    public string[] TypeOptions { get; } = ["Fact", "Preference", "Decision", "Lesson", "Note"];
    public string[] StatusOptions { get; } = ["Active", "Superseded", "Archived"];

    public async Task LoadMemoriesAsync()
    {
        IsLoading = true;
        _cts?.Cancel();
        _cts = new CancellationTokenSource();

        try
        {
            _logger.LogInformation("Loading memories (all={All}, roots={Roots}, global={Global}, type={Type}, tier={Tier})...", Scope.IsAllSelected, string.Join(",", Scope.SelectedRoots), GlobalIncluded, SelectedType, Tier);
            var roots = Scope.IsAllSelected ? null : Scope.SelectedRoots.ToList();
            var result = await _apiClient.GetMemoriesAsync(
                Scope.IsAllSelected,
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
            if (IsConnected) StatusText = $"Connected | {MatchingCount} of {TotalInScope} memories";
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
        if (_settingsStore.GetInstanceUiState(_instance.Id)?.MemoryUi is not { } state) return;

        _selectedType = string.IsNullOrWhiteSpace(state.SelectedType) ? "All" : state.SelectedType;
        _tier = string.IsNullOrWhiteSpace(state.Tier) ? "all" : state.Tier;
        _globalIncluded = state.GlobalIncluded;
        Scope.Restore(state.AllSelected, state.SelectedRoots);
    }

    private void PersistMemoryUiState()
    {
        var current = _settingsStore.GetInstanceUiState(_instance.Id) ??
            new DesktopSettingsStore.InstanceUiState(null, null, null, null);
        _settingsStore.SetInstanceUiState(_instance.Id, current with
        {
            MemoryUi = new DesktopSettingsStore.MemoryUiState(
                Scope.IsAllSelected,
                Scope.IsAllSelected ? [] : [.. Scope.SelectedRoots],
                SelectedType,
                Tier,
                GlobalIncluded),
        });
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
        if (!Scope.IsEmpty)
        {
            foreach (var workspace in Scope.Workspaces)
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

    /// <summary>The page is shown. The workspaces come first: the remembered selection needs them.</summary>
    public async Task OpenAsync()
    {
        await LoadWorkspacesAsync();
        await LoadMemoriesAsync();
    }

    public async Task LoadWorkspacesAsync()
    {
        await Scope.LoadAsync();
        RebuildCreateScopeOptions();
    }

    private void OnScopeChanged()
    {
        this.RaisePropertyChanged(nameof(TierApplies));
        this.RaisePropertyChanged(nameof(ScopeDisplay));
        this.RaisePropertyChanged(nameof(EmptyStateText));
        PersistMemoryUiState();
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
        Scope.SelectionChanged -= OnScopeChanged;
        Scope.Dispose();
        _searchDebounceTimer?.Stop();
        _errorDismissTimer?.Stop();
    }
}
