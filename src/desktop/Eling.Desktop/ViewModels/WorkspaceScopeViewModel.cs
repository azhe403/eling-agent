using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Eling.Core.Workspaces;
using Eling.Desktop.Models;
using Eling.Desktop.Services;
using Microsoft.Extensions.Logging;
using ReactiveUI;
using ReactiveUI.Reactive;

namespace Eling.Desktop.ViewModels;

/// <summary>
/// Which workspaces a page covers: the tree of a <see cref="Controls.WorkspaceScopePanel"/>, its
/// grouping, what is open in it and what is ticked. Each page has its own.
/// </summary>
public sealed class WorkspaceScopeViewModel : ViewModelBase, IDisposable
{
    private static readonly WorkspaceGroupMode[] Modes = [WorkspaceGroupMode.Flat, WorkspaceGroupMode.Repo, WorkspaceGroupMode.Folder];

    private readonly ElingApiClient _api;
    private readonly ElingInstance _instance;
    private readonly DesktopSettingsStore? _settingsStore;
    private readonly ILogger _logger;
    private readonly WorkspaceExpansionState _expansionState = new();
    private List<MemoryWorkspaceNode> _rootNodes = [];
    private WorkspaceTreesDto? _treesDto;
    private CancellationTokenSource? _treesTokenSource;
    private HashSet<string>? _wantedRootSet;
    private bool _isAllSelected = true;
    private bool _isChanging;

    public WorkspaceScopeViewModel(
        ElingApiClient api,
        ElingInstance instance,
        DesktopSettingsStore? settingsStore,
        ILogger logger)
    {
        _api = api;
        _instance = instance;
        _settingsStore = settingsStore;
        _logger = logger;
        var saved = Array.IndexOf(Modes, settingsStore?.GetInstanceUiState(instance.Id)?.WorkspaceGroupMode ?? WorkspaceGroupMode.Repo);
        Grouping = new ChoiceGroupViewModel(
            "Group workspaces",
            [
                new("Flat", "One row per workspace"),
                new("Repo", "One entry per git repository, with its worktrees below it"),
                new("Folder", "Nested by the folders that hold the workspaces")
            ],
            OnGroupingChanged,
            selectedIndex: saved < 0 ? Array.IndexOf(Modes, WorkspaceGroupMode.Repo) : saved);
    }

    /// <summary>Other workspaces are ticked. Not raised by <see cref="Restore"/>.</summary>
    public event Action? SelectionChanged;

    /// <summary>Every registered workspace, also one whose process has ended.</summary>
    public ObservableCollection<WorkspaceItem> Workspaces { get; } = [];

    /// <summary>The rows of the tree that are not inside a closed one.</summary>
    public ObservableCollection<MemoryWorkspaceNode> VisibleNodes { get; } = [];

    public ChoiceGroupViewModel Grouping { get; }

    public bool IsEmpty => Workspaces.Count == 0;

    public bool IsAllSelected
    {
        get => _isAllSelected;
        private set
        {
            this.RaiseAndSetIfChanged(ref _isAllSelected, value);
            this.RaisePropertyChanged(nameof(SummaryText));
        }
    }

    public string SummaryText => IsAllSelected
        ? "All workspaces"
        : Selected switch
        {
            [] => "No workspace selected",
            [var only] => only.Name,
            var several => $"{several.Count} workspaces selected"
        };

    public IReadOnlyList<WorkspaceItem> Selected => [.. Workspaces.Where(workspace => workspace.IsSelected)];

    public IReadOnlyList<string> SelectedRoots => [.. Selected.Select(workspace => workspace.Root)];

    private WorkspaceGroupMode Mode => Modes[Grouping.Choices.ToList().IndexOf(Grouping.Selected)];

    public void SelectAll()
    {
        if (!IsAllSelected) Change(() => MemoryWorkspaceSelection.SetAll(Workspaces, true), isAll: true);
    }

    /// <summary>The name of a row selects that workspace alone; its box ticks everything below it.</summary>
    public void SelectOnly(WorkspaceItem? workspace)
    {
        if (workspace is not null) Change(() => MemoryWorkspaceSelection.SelectOnly(Workspaces, workspace), isAll: false);
    }

    public void SelectRoot(string root) => SelectOnly(Find(root));

    public void ToggleGroup(MemoryWorkspaceNode node) => Change(() => MemoryWorkspaceSelection.ToggleGroup(node.Group));

    public void ToggleExpanded(MemoryWorkspaceNode node)
    {
        node.IsExpanded = !node.IsExpanded;
        _expansionState.Set(node.Id, node.IsExpanded);
        _ = SaveExpansionAsync();
        ShowVisibleNodes();
    }

    /// <summary>Puts a remembered selection back; before the workspaces are known it waits for them.</summary>
    public void Restore(bool isAll, IReadOnlyCollection<string> roots)
    {
        _wantedRootSet = isAll ? null : new HashSet<string>(roots, StringComparer.OrdinalIgnoreCase);
        _isChanging = true;
        try
        {
            foreach (var workspace in Workspaces) workspace.IsSelected = _wantedRootSet?.Contains(workspace.Root) ?? true;
        }
        finally
        {
            _isChanging = false;
        }

        IsAllSelected = isAll || (Workspaces.Count > 0 && Workspaces.All(workspace => workspace.IsSelected));
        if (Workspaces.Count > 0) _wantedRootSet = null;
        MemoryWorkspaceTree.RefreshAggregates(_rootNodes);
    }

    /// <summary>
    /// Reads the workspaces and the tree. Lists the registered ones too, so a workspace stays after
    /// its process ended, and skips those without a codebase, as the dashboard does.
    /// </summary>
    public async Task LoadAsync()
    {
        try
        {
            Merge(await _api.GetAllCoordinatorRuntimesAsync());
            _treesDto = await _api.GetWorkspaceTreesAsync(WorkspaceGroupModes.ToWireValue(Mode)) ?? _treesDto;

            // Shared with the dashboard. When it cannot be read, what is open here stays open.
            if (await _api.GetWorkspaceExpansionAsync() is { } expansion) _expansionState.Replace(expansion.Expanded, expansion.Collapsed);
            ShowTree();

            // Later loads follow what is ticked now, not what was remembered.
            _wantedRootSet = null;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to load the workspaces");
        }
    }

    public void Dispose()
    {
        _treesTokenSource?.Cancel();
        _treesTokenSource?.Dispose();
        _treesTokenSource = null;
    }

    /// <summary>Known workspaces keep their object, and with it their tick.</summary>
    private void Merge(IEnumerable<CoordinatorRuntimeDto> runtimes)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var runtime in runtimes)
        {
            var root = string.IsNullOrWhiteSpace(runtime.WorkspaceRoot) ? runtime.HeadScopeRoot : runtime.WorkspaceRoot;
            if (!runtime.CodebaseEnabled || string.IsNullOrWhiteSpace(root)) continue;
            if (string.Equals(root, "UserScope", StringComparison.OrdinalIgnoreCase) || !seen.Add(root)) continue;
            if (Find(root) is { } known)
            {
                known.UpdateRuntime(runtime.DataDirectory, runtime.RepositoryRoot, runtime.IsAlive);
                continue;
            }

            var added = new WorkspaceItem(root, runtime.DataDirectory, runtime.RepositoryRoot)
            {
                IsAlive = runtime.IsAlive,
                IsSelected = _wantedRootSet?.Contains(root) ?? IsAllSelected
            };
            added.SelectionChanged += OnItemSelectionChanged;
            Workspaces.Add(added);
        }

        foreach (var ended in Workspaces.Where(workspace => !seen.Contains(workspace.Root)).ToList())
        {
            ended.SelectionChanged -= OnItemSelectionChanged;
            Workspaces.Remove(ended);
        }

        this.RaisePropertyChanged(nameof(IsEmpty));
    }

    private void OnGroupingChanged()
    {
        if (_settingsStore is not null)
        {
            var current = _settingsStore.GetInstanceUiState(_instance.Id) ?? new DesktopSettingsStore.InstanceUiState(null, null, null, null);
            _settingsStore.SetInstanceUiState(_instance.Id, current with { WorkspaceGroupMode = Mode });
        }

        _ = LoadTreeAsync();
    }

    /// <summary>Cancels the previous request, so a slow answer for the old grouping never replaces the new one.</summary>
    private async Task LoadTreeAsync()
    {
        _treesTokenSource?.Cancel();
        _treesTokenSource?.Dispose();
        var source = new CancellationTokenSource();
        _treesTokenSource = source;
        var token = source.Token;
        try
        {
            var trees = await _api.GetWorkspaceTreesAsync(WorkspaceGroupModes.ToWireValue(Mode), cancellationToken: token);
            if (token.IsCancellationRequested || trees is null) return;
            _treesDto = trees;
            ShowTree();
        }
        catch (OperationCanceledException)
        {
            _logger.LogDebug("The workspace tree is not needed any more: another grouping was chosen");
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to load the workspace tree");
        }
    }

    private async Task SaveExpansionAsync()
    {
        var (expanded, collapsed) = _expansionState.ToLists();
        await _api.SetWorkspaceExpansionAsync(new WorkspaceExpansionDto(expanded, collapsed));
    }

    private void ShowTree()
    {
        _rootNodes = _treesDto is null ? [] : WorkspaceTreeMapper.ToMemoryNodes(_treesDto.Nodes, Find);
        MemoryWorkspaceTree.ApplyExpansion(_rootNodes, _expansionState);
        MemoryWorkspaceTree.RefreshAggregates(_rootNodes);
        ShowVisibleNodes();
    }

    private void ShowVisibleNodes()
    {
        VisibleNodes.Clear();
        foreach (var node in MemoryWorkspaceTree.FlattenVisible(_rootNodes)) VisibleNodes.Add(node);
    }

    private WorkspaceItem? Find(string root) =>
        Workspaces.FirstOrDefault(workspace => string.Equals(workspace.Root, root, StringComparison.OrdinalIgnoreCase));

    /// <summary>Ticks several at once, but tells the page only when all of them are done.</summary>
    private void Change(Action change, bool? isAll = null)
    {
        _isChanging = true;
        try
        {
            change();
        }
        finally
        {
            _isChanging = false;
        }

        OnSelectionChanged(isAll);
    }

    private void OnItemSelectionChanged(object? sender, EventArgs e)
    {
        if (!_isChanging) OnSelectionChanged();
    }

    private void OnSelectionChanged(bool? isAll = null)
    {
        IsAllSelected = isAll ?? (Workspaces.Count > 0 && Workspaces.All(workspace => workspace.IsSelected));
        MemoryWorkspaceTree.RefreshAggregates(_rootNodes);
        SelectionChanged?.Invoke();
    }
}
