using System;
using System.Text.Json;
using System.Threading.Tasks;
using Eling.Desktop.Formatting;
using Eling.Desktop.Models;
using Microsoft.Extensions.Logging;
using ReactiveUI;
using ReactiveUI.Reactive;

namespace Eling.Desktop.ViewModels;

/// <summary>The raw query console: search and count with a Query DSL.</summary>
public sealed partial class ElasticsearchViewModel
{
    private string _queryText = "";
    private string _aggsText = "";
    private string _resultText = "";
    private int _querySize = 25;
    private bool _isRunning;

    public string QueryText
    {
        get => _queryText;
        set => this.RaiseAndSetIfChanged(ref _queryText, value ?? "");
    }

    public string AggsText
    {
        get => _aggsText;
        set => this.RaiseAndSetIfChanged(ref _aggsText, value ?? "");
    }

    /// <summary>The backend serves at most 100 documents per search.</summary>
    public decimal? QuerySize
    {
        get => _querySize;
        set
        {
            _querySize = (int)Math.Clamp(value ?? 25, 1, 100);
            this.RaisePropertyChanged();
        }
    }

    public string ResultText
    {
        get => _resultText;
        private set
        {
            this.RaiseAndSetIfChanged(ref _resultText, value);
            this.RaisePropertyChanged(nameof(HasResult));
        }
    }

    public bool HasResult => _resultText.Length > 0;

    public ControlMessage QueryMessage { get; } = new();

    public bool IsRunning
    {
        get => _isRunning;
        private set => this.RaiseAndSetIfChanged(ref _isRunning, value);
    }

    public async Task RunSearchAsync()
    {
        if (_connectionDto is not { } connection || !HasIndex || IsRunning) return;
        if (!TryParse(QueryText, out var query) || !TryParse(AggsText, out var aggs)) return;
        var generation = _indexGeneration;
        IsRunning = true;
        var result = await _apiClient.SearchEsAsync(connection.Id, _indexName, _querySize, query, aggs);
        if (generation != _indexGeneration) return;
        IsRunning = false;
        if (!result.IsSuccess || result.Value is not { } found)
        {
            QueryMessage.Error(result.Describe("The search failed"));
            return;
        }

        QueryMessage.Info($"{found.Total} hits in {found.TookMs} ms");
        ResultText = EsText.Indented(found);
    }

    public async Task RunCountAsync()
    {
        if (_connectionDto is not { } connection || !HasIndex || IsRunning) return;
        if (!TryParse(QueryText, out var query)) return;
        var generation = _indexGeneration;
        IsRunning = true;
        var result = await _apiClient.CountEsAsync(connection.Id, _indexName, query);
        if (generation != _indexGeneration) return;
        IsRunning = false;
        if (!result.IsSuccess || result.Value is not { } counted)
        {
            QueryMessage.Error(result.Describe("The count failed"));
            return;
        }

        QueryMessage.Info($"{counted.Count} documents match ({counted.TookMs} ms)");
    }

    /// <summary>The typed query stays for the same index only.</summary>
    private void ResetQuery()
    {
        QueryText = "";
        AggsText = "";
        ResultText = "";
        QueryMessage.Clear();
        IsRunning = false;
    }

    private bool TryParse(string text, out JsonElement? element)
    {
        element = null;
        if (string.IsNullOrWhiteSpace(text)) return true;
        try
        {
            using var document = JsonDocument.Parse(text);
            element = document.RootElement.Clone();
            return true;
        }
        catch (JsonException ex)
        {
            _logger.LogDebug(ex, "The typed query is not JSON");
            QueryMessage.Error($"Invalid JSON: {ex.Message}");
            return false;
        }
    }
}
