using System.Collections.Generic;
using ReactiveUI;
using ReactiveUI.Reactive;

namespace Eling.Desktop.Models;

/// <summary>
/// One codebase search tab: its own query, match scope, workspace selection and
/// last stats, so switching tabs brings back the search that tab was left on.
/// </summary>
public sealed class CodebaseSearchTab : ReactiveObject
{
    private string _query;
    private string _searchScope;
    private CodebaseSearchStatsDto? _stats;
    private bool _isActive;

    public CodebaseSearchTab(
        string id,
        string query,
        string searchScope,
        bool allSelected,
        IReadOnlyList<string> selectedRoots)
    {
        Id = id;
        _query = query;
        _searchScope = searchScope;
        AllSelected = allSelected;
        SelectedRoots = selectedRoots;
    }

    public string Id { get; }

    public bool AllSelected { get; set; }

    public IReadOnlyList<string> SelectedRoots { get; set; }

    public string Query
    {
        get => _query;
        set
        {
            this.RaiseAndSetIfChanged(ref _query, value);
            this.RaisePropertyChanged(nameof(Header));
        }
    }

    public string SearchScope
    {
        get => _searchScope;
        set => this.RaiseAndSetIfChanged(ref _searchScope, value);
    }

    public CodebaseSearchStatsDto? Stats
    {
        get => _stats;
        set => this.RaiseAndSetIfChanged(ref _stats, value);
    }

    public bool IsActive
    {
        get => _isActive;
        set => this.RaiseAndSetIfChanged(ref _isActive, value);
    }

    public string Header => string.IsNullOrWhiteSpace(Query) ? "New search" : Query.Trim();
}
