using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Eling.Desktop.Models;
using ReactiveUI;
using ReactiveUI.Reactive;

namespace Eling.Desktop.ViewModels;

/// <summary>The tree: the Playground, then every module with its folders and requests.</summary>
public partial class ApikerViewModel
{
    private const string OpenApiSource = "openapi";

    private readonly Dictionary<string, ApikerModuleDetailDto> _moduleDetails = new(StringComparer.Ordinal);
    private readonly HashSet<string> _collapsedSet = new(StringComparer.Ordinal);
    private readonly HashSet<string> _openFolderSet = new(StringComparer.Ordinal);
    private Dictionary<string, ApikerRequestRow> _requestRowsById = new(StringComparer.Ordinal);
    private IReadOnlyList<ApikerRequestDto> _playgroundEntries = [];
    private IReadOnlyList<string> _playgroundFolders = [];
    private string _detailText = "";
    private bool _isSortedDescending;

    public bool IsSortedDescending
    {
        get => _isSortedDescending;
        private set
        {
            this.RaiseAndSetIfChanged(ref _isSortedDescending, value);
            this.RaisePropertyChanged(nameof(SortArrow));
        }
    }

    public bool ShowsModuleSettings => HasModule && !HasSelectedRequest;

    public bool ShowsNothing => !HasSelection && !HasSelectedRequest;

    public string SortArrow => IsSortedDescending ? "↓" : "↑";

    /// <summary>A reimport owns the method and path, so the backend refuses to change them.</summary>
    public bool IsRequestLocked => SelectedRequest?.IsTracked == true;

    public Task ToggleSortAsync()
    {
        IsSortedDescending = !IsSortedDescending;
        return LoadAsync();
    }

    /// <summary>Reads every module, since the tree shows the requests of all of them. One that cannot be read keeps what is known.</summary>
    private async Task ReadWorkspaceAsync(IReadOnlyList<ApikerModuleNodeDto> tree)
    {
        var ids = ApikerTreeRow.Flatten(tree).Select(row => row.Id).ToList();
        var playground = _apiClient.GetApikerPlaygroundAsync();
        var folders = _apiClient.GetApikerPlaygroundFoldersAsync();
        var details = await Task.WhenAll(ids.Select(id => _apiClient.GetApikerModuleAsync(id)));
        _playgroundEntries = (await playground).Value ?? _playgroundEntries;
        _playgroundFolders = (await folders).Value ?? _playgroundFolders;
        _moduleTree = tree;
        foreach (var gone in _moduleDetails.Keys.Except(ids).ToList()) _moduleDetails.Remove(gone);
        foreach (var detail in details.OfType<ApikerModuleDetailDto>()) _moduleDetails[detail.Module.Id] = detail;
    }

    /// <summary>Shows what was read, with the same module or request open as before when it still exists.</summary>
    private void ShowWorkspace()
    {
        RefreshRequestRows();
        SyncTabs();
        if (SelectedModule is { } selected)
        {
            var row = FindModule(selected.Id);
            var isSame = ReferenceEquals(row, selected);
            SelectedModule = row;
            if (isSame && _moduleDetails.TryGetValue(selected.Id, out var detail)) ApplyDetail(detail);
        }

        RebuildTreeRows();
        RefreshEnvironments();
    }

    private ApikerTreeRow? FindModule(string id) =>
        ModuleRows.FirstOrDefault(row => row.IsModule && row.Id == id)
        ?? ApikerTreeRow.Flatten(_moduleTree).FirstOrDefault(row => row.Id == id);

    private void OpenRequest(ApikerTreeRow row)
    {
        ActivateTab(OpenRequestTab(row.Request!));
    }

    private void ClearModule()
    {
        StashModuleDraft();
        _module = null;
        _detailText = "";
        _environmentsSource = [];
        RequestRows.Clear();
        ResetGeneral();
        ResetHeaders();
        ResetEnvironments();
        ApplySources([]);
        RefreshMutationGuard();
        this.RaisePropertyChanged(nameof(HasModule));
        this.RaisePropertyChanged(nameof(ShowsModuleSettings));
    }

    /// <summary>One row object per request, kept while the request is the same, so the open one stays open.</summary>
    private void RefreshRequestRows()
    {
        var next = new Dictionary<string, ApikerRequestRow>(StringComparer.Ordinal);
        foreach (var entry in _playgroundEntries) Add(entry, false, false, false);
        AddModules(_moduleTree, false);
        _requestRowsById = next;

        void AddModules(IReadOnlyList<ApikerModuleNodeDto> nodes, bool hasSourceAbove)
        {
            foreach (var node in nodes)
            {
                var detail = _moduleDetails.GetValueOrDefault(node.Id);
                var hasSource = hasSourceAbove || detail is { SpecSources.Count: > 0 };
                var hasUrlSource = HasUrlSource(node.Id);
                foreach (var request in detail?.Requests ?? [])
                {
                    var isTracked = request.Source == OpenApiSource
                        && detail!.SpecSources.Any(source => source.Id == request.SpecSourceId && source.Kind == "url");
                    Add(request, hasSource, hasUrlSource, isTracked);
                }

                AddModules(node.Children, hasSource);
            }
        }

        void Add(ApikerRequestDto request, bool hasSource, bool hasUrlSource, bool isTracked)
        {
            var known = _requestRowsById.GetValueOrDefault(request.Id);
            var isKnown = known is not null
                && ReferenceEquals(known.Request, request)
                && known.HasSpecSource == hasSource
                && known.HasUrlSource == hasUrlSource
                && known.IsTracked == isTracked;
            next[request.Id] = isKnown ? known! : new ApikerRequestRow(request, hasSource, hasUrlSource, isTracked);
        }
    }

    private bool HasUrlSource(string moduleId) =>
        _moduleDetails.GetValueOrDefault(moduleId)?.SpecSources.Any(source => source.Kind == "url") == true;

    private bool HasAnySource(string moduleId) =>
        _moduleDetails.GetValueOrDefault(moduleId) is { SpecSources.Count: > 0 };

    /// <summary>Changes only the rows that differ, so the list keeps its place.</summary>
    private void RebuildTreeRows()
    {
        var next = BuildTreeRows();
        var start = 0;
        while (start < next.Count && start < ModuleRows.Count && next[start].Matches(ModuleRows[start])) start++;
        var end = 0;
        while (end < next.Count - start && end < ModuleRows.Count - start && next[^(end + 1)].Matches(ModuleRows[^(end + 1)])) end++;

        _suppressTreeSelection = true;
        try
        {
            for (var index = ModuleRows.Count - end - 1; index >= start; index--) ModuleRows.RemoveAt(index);
            for (var index = start; index < next.Count - end; index++) ModuleRows.Insert(index, next[index]);
        }
        finally
        {
            _suppressTreeSelection = false;
        }

        SyncTreeSelection();
    }

    private List<ApikerTreeRow> BuildTreeRows()
    {
        var rows = new List<ApikerTreeRow>();
        var isPlaygroundOpen = !_collapsedSet.Contains(ApikerTreeRow.PlaygroundId);
        rows.Add(WithMenu(ApikerTreeRow.ForPlayground(_playgroundEntries.Count, isPlaygroundOpen)));
        if (isPlaygroundOpen) AddRequests("", _playgroundEntries, _playgroundFolders.Order(StringComparer.OrdinalIgnoreCase), 1);
        AddModules(_moduleTree, 0);
        return rows;

        void AddModules(IReadOnlyList<ApikerModuleNodeDto> nodes, int depth)
        {
            foreach (var node in nodes)
            {
                var detail = _moduleDetails.GetValueOrDefault(node.Id);
                var requests = detail?.Requests ?? [];
                var isOpen = !_collapsedSet.Contains(node.Id);
                rows.Add(WithMenu(ApikerTreeRow.ForModule(
                    node,
                    depth,
                    canExpand: node.Children.Count > 0 || requests.Count > 0,
                    isExpanded: isOpen,
                    hasImportError: detail?.SpecSources.Any(source => !string.IsNullOrEmpty(source.LastError)) == true)));
                if (!isOpen) continue;
                AddRequests(node.Id, requests, [], depth + 1);
                AddModules(node.Children, depth + 1);
            }
        }

        void AddRequests(string moduleId, IReadOnlyList<ApikerRequestDto> requests, IEnumerable<string> folders, int depth) =>
            AddFolder(moduleId, ApikerFolderNode.Build(requests.Select(request => _requestRowsById[request.Id]), folders), depth);

        void AddFolder(string moduleId, ApikerFolderNode parent, int depth)
        {
            foreach (var folder in parent.Folders)
            {
                var isOpen = _openFolderSet.Contains(ApikerTreeRow.FolderId(moduleId, folder.Path));
                rows.Add(WithMenu(ApikerTreeRow.ForFolder(moduleId, folder, depth, isOpen)));
                if (isOpen) AddFolder(moduleId, folder, depth + 1);
            }

            foreach (var request in parent.Requests) rows.Add(WithMenu(ApikerTreeRow.ForRequest(request, depth)));
        }
    }

    /// <summary>Opens or closes a row. Folders start closed, everything else open.</summary>
    private void ToggleModule(ApikerTreeRow? row)
    {
        if (row is null || row.IsRequest) return;
        var toggledSet = row.IsFolder ? _openFolderSet : _collapsedSet;
        if (!toggledSet.Remove(row.Id)) toggledSet.Add(row.Id);
        RebuildTreeRows();
    }

    /// <summary>Opens everything above a folder and the folder, so that something new in it is seen.</summary>
    private void ShowFolder(string moduleId, string? path)
    {
        _collapsedSet.Remove(moduleId.Length == 0 ? ApikerTreeRow.PlaygroundId : moduleId);
        if (ApikerFolderNode.CleanPath(path ?? "") is not { } clean) return;
        for (var at = clean.IndexOf('/'); at >= 0; at = clean.IndexOf('/', at + 1)) _openFolderSet.Add(ApikerTreeRow.FolderId(moduleId, clean[..at]));
        _openFolderSet.Add(ApikerTreeRow.FolderId(moduleId, clean));
    }
}
