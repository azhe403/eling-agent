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
    private DatabaseConnectionDto? _connectionDto;
    private EsIndexDetailDto? _detailDto;
    private string _indexName = "";
    private bool _isSystemIncluded;
    private bool _isLoadingIndices;
    private string _view = "discover";
    private int _connectionGeneration;
    private int _indexGeneration;

    public ElasticsearchViewModel(ElingApiClient apiClient, ILogger logger)
    {
        _apiClient = apiClient;
        _logger = logger;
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
        _connectionGeneration++;
        Indices.Clear();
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
        Indices.Clear();
        foreach (var index in list.OrderBy(item => item.Name, StringComparer.Ordinal))
        {
            Indices.Add(new EsIndexRow(index) { IsSelected = index.Name == _indexName });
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
        foreach (var row in Indices) row.IsSelected = row.Name == index;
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
