using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using Eling.Desktop.Formatting;
using Eling.Desktop.Models;
using Eling.Desktop.Services;
using Microsoft.Extensions.Logging;
using ReactiveUI;
using ReactiveUI.Reactive;

namespace Eling.Desktop.ViewModels;

/// <summary>
/// The Elasticsearch panel of the Databases page: the indices, and for one index the
/// Discover, Mapping and Query views of the dashboard. Everything is read-only.
/// </summary>
public sealed partial class ElasticsearchViewModel : ViewModelBase
{
    private readonly ElingApiClient _apiClient;
    private readonly ILogger _logger;
    private readonly DesktopSettingsStore? _settingsStore;
    private readonly HashSet<string> _expandedGroups = new(StringComparer.Ordinal);
    private const int CountBatchSize = 100;
    private List<EsIndexDto> _allIndices = [];
    private readonly Dictionary<string, long> _docCounts = new(StringComparer.Ordinal);
    private List<EsDataViewDto> _dataViews = [];
    private bool _isGroupedByDate;
    private string _indexQuery = "";
    private DatabaseConnectionDto? _connectionDto;
    private EsIndexDetailDto? _detailDto;
    private string _indexName = "";
    private bool _isSystemIncluded;
    private bool _isLoadingIndices;
    private string _view = "discover";
    private int _connectionGeneration;
    private int _indexGeneration;

    public ElasticsearchViewModel(ElingApiClient apiClient, ILogger logger, DesktopSettingsStore? settingsStore = null)
    {
        _apiClient = apiClient;
        _logger = logger;
        _settingsStore = settingsStore;
        _isGroupedByDate = settingsStore?.GetEsGroupByDate() ?? false;
    }

    public ObservableCollection<EsIndexRow> Indices { get; } = [];

    public ControlMessage Message { get; } = new();

    public bool IsOpen => _connectionDto is not null;

    public string ConnectionName => _connectionDto?.Name ?? "";

    public string IndexName => _indexName;

    public bool HasIndex => _indexName.Length > 0;

    public bool HasNoIndex => !HasIndex;

    public bool IsLoadingIndices
    {
        get => _isLoadingIndices;
        private set => this.RaiseAndSetIfChanged(ref _isLoadingIndices, value);
    }

    public bool IsSystemIncluded
    {
        get => _isSystemIncluded;
        set
        {
            this.RaiseAndSetIfChanged(ref _isSystemIncluded, value);
            _ = LoadIndicesAsync();
        }
    }

    /// <summary>Folds dated indices into one row per family; remembered across launches.</summary>
    public bool IsGroupedByDate
    {
        get => _isGroupedByDate;
        set
        {
            this.RaiseAndSetIfChanged(ref _isGroupedByDate, value);
            // A data-view connection keeps its toggle for the session only.
            if (_connectionDto?.ShowIndicesAsDataViews != true) _settingsStore?.SetEsGroupByDate(value);
            RebuildIndexRows();
        }
    }

    /// <summary>The search over the grouped list. It only filters while the list is grouped.</summary>
    public string IndexQuery
    {
        get => _indexQuery;
        set
        {
            this.RaiseAndSetIfChanged(ref _indexQuery, value);
            RebuildIndexRows();
        }
    }

    public bool IsDiscover => _view == "discover";

    public bool IsMapping => _view == "mapping";

    public bool IsQuery => _view == "query";

    public string MappingSummary => _detailDto is { } detail ? $"{detail.DocsCount} docs \u00b7 {EsText.Bytes(detail.StoreSizeBytes)}" : "";

    public string MappingsText => _detailDto is { } detail ? EsText.Indented(detail.Mappings) : "";

    public string SettingsText => _detailDto is { } detail ? EsText.Indented(detail.Settings) : "";

    public void ShowView(string view)
    {
        _view = view;
        this.RaisePropertyChanged(nameof(IsDiscover));
        this.RaisePropertyChanged(nameof(IsMapping));
        this.RaisePropertyChanged(nameof(IsQuery));
    }

    /// <summary>Shows a connection, or forgets it with null. The same connection again keeps everything.</summary>
    public async Task OpenAsync(DatabaseConnectionDto? connection)
    {
        if (connection?.Id == _connectionDto?.Id)
        {
            _connectionDto = connection;
            return;
        }

        _connectionDto = connection;
        // A data-view connection opens grouped; any other keeps the remembered choice.
        _isGroupedByDate = connection?.ShowIndicesAsDataViews == true || (_settingsStore?.GetEsGroupByDate() ?? false);
        _connectionGeneration++;
        _dataViews = connection?.DataViews?.ToList() ?? [];
        Indices.Clear();
        _allIndices = [];
        _expandedGroups.Clear();
        _docCounts.Clear();
        ResetIndex("");
        Message.Clear();
        this.RaisePropertyChanged(nameof(IsOpen));
        this.RaisePropertyChanged(nameof(ConnectionName));
        if (connection is not null) await LoadIndicesAsync();
    }

    public async Task LoadIndicesAsync()
    {
        if (_connectionDto is not { } connection) return;
        var generation = _connectionGeneration;
        IsLoadingIndices = true;
        var result = await _apiClient.GetEsIndicesAsync(connection.Id, IsSystemIncluded);
        if (generation != _connectionGeneration) return;
        IsLoadingIndices = false;
        if (!result.IsSuccess || result.Value is not { } list)
        {
            Message.Error(result.Describe("The indices failed to load"));
            return;
        }

        Message.Clear();
        _allIndices = list.ToList();
        _docCounts.Clear();
        RebuildIndexRows();
    }

    /// <summary>Clears the index search.</summary>
    public void ClearIndexQuery() => IndexQuery = "";

    /// <summary>Expands or collapses one date family; opening it counts its members whose count is unknown.</summary>
    public async Task ToggleGroupAsync(EsIndexRow row)
    {
        if (!row.IsGroup) return;
        if (!_expandedGroups.Contains(row.Key)) await LoadCountsAsync(row.Target.Split(','));
        if (!_expandedGroups.Remove(row.Key)) _expandedGroups.Add(row.Key);
        RebuildIndexRows();
    }

    /// <summary>Opens a date family as one target: exactly its own member indices, counted first when unknown.</summary>
    public async Task OpenRowAsync(EsIndexRow row)
    {
        if (row.IsGroup) await LoadCountsAsync(row.Target.Split(','));
        await SelectIndexAsync(row.Target);
    }

    /// <summary>Counts the withheld members in batches; a failed batch is logged and leaves its rows without numbers.</summary>
    private async Task LoadCountsAsync(IReadOnlyList<string> names)
    {
        if (_connectionDto is not { } connection) return;
        var unknown = names
            .Where(name => !_docCounts.ContainsKey(name) && _allIndices.Any(index => index.Name == name && index.DocsCount is null))
            .Distinct(StringComparer.Ordinal)
            .ToList();
        var generation = _connectionGeneration;
        for (var start = 0; start < unknown.Count; start += CountBatchSize)
        {
            var batch = unknown.GetRange(start, Math.Min(CountBatchSize, unknown.Count - start));
            var result = await _apiClient.GetEsDocCountsAsync(connection.Id, batch);
            if (generation != _connectionGeneration) return;
            if (!result.IsSuccess || result.Value is not { } answer)
            {
                _logger.LogWarning("Elasticsearch document counts failed for {Id}", connection.Id);
                break;
            }

            foreach (var pair in answer.Counts) _docCounts[pair.Key] = pair.Value;
        }

        if (unknown.Count > 0) RebuildIndexRows();
    }

    /// <summary>The list with the counts that were read filled in where the list withheld one.</summary>
    private List<EsIndexDto> IndicesWithCounts() =>
        _allIndices
            .Select(index => index.DocsCount is null && _docCounts.TryGetValue(index.Name, out var count) ? index with { DocsCount = count } : index)
            .ToList();

    /// <summary>Draws the list: flat by name, or folded by date with the search applied first.</summary>
    private void RebuildIndexRows()
    {
        Indices.Clear();
        // Data views come first, above the automatic groups; the search applies to them only when grouped.
        foreach (var view in _isGroupedByDate ? EsIndexGrouping.FilterDataViews(_dataViews, _indexQuery) : _dataViews)
        {
            var row = new EsIndexRow(view, _isGroupedByDate ? _indexQuery : "");
            row.IsSelected = row.Target == _indexName;
            Indices.Add(row);
        }

        var indices = IndicesWithCounts();
        if (!_isGroupedByDate)
        {
            foreach (var index in indices.OrderBy(item => item.Name, StringComparer.Ordinal))
            {
                Indices.Add(new EsIndexRow(index, "", 0) { IsSelected = index.Name == _indexName });
            }

            return;
        }

        foreach (var entry in EsIndexGrouping.Group(EsIndexGrouping.Filter(indices, _indexQuery), foldSingles: _connectionDto?.ShowIndicesAsDataViews == true))
        {
            if (!entry.IsGroup)
            {
                var only = entry.Indices[0];
                Indices.Add(new EsIndexRow(only, _indexQuery, 0) { IsSelected = only.Name == _indexName });
                continue;
            }

            var group = new EsIndexRow(entry, _indexQuery, _expandedGroups.Contains(entry.Key));
            group.IsSelected = group.Target == _indexName;
            Indices.Add(group);
            if (!_expandedGroups.Contains(entry.Key)) continue;
            foreach (var index in entry.Indices)
            {
                Indices.Add(new EsIndexRow(index, _indexQuery, 1) { IsSelected = index.Name == _indexName });
            }
        }
    }

    public async Task SelectIndexAsync(string index)
    {
        if (_connectionDto is not { } connection || index == _indexName) return;
        ResetIndex(index);
        var generation = _indexGeneration;
        var result = await _apiClient.GetEsIndexAsync(connection.Id, index);
        if (generation != _indexGeneration) return;
        if (result.IsSuccess && result.Value is { } detail)
        {
            ShowDetail(detail);
        }
        else
        {
            Message.Error(result.Describe("The mapping failed to load"));
        }

        await RefreshAsync();
    }

    private void ResetIndex(string index)
    {
        RememberChoices();
        _indexGeneration++;
        _indexName = index;
        foreach (var row in Indices) row.IsSelected = row.Target == index;
        ShowDetail(null);
        RestoreChoices();
        ResetQuery();
        Message.Clear();
        this.RaisePropertyChanged(nameof(IndexName));
        this.RaisePropertyChanged(nameof(HasIndex));
        this.RaisePropertyChanged(nameof(HasNoIndex));
    }

    private void ShowDetail(EsIndexDetailDto? detail)
    {
        _detailDto = detail;
        ShowFields(detail);
        this.RaisePropertyChanged(nameof(MappingSummary));
        this.RaisePropertyChanged(nameof(MappingsText));
        this.RaisePropertyChanged(nameof(SettingsText));
    }
}
