using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Eling.Desktop.Formatting;
using Eling.Desktop.Models;
using ReactiveUI;
using ReactiveUI.Reactive;

namespace Eling.Desktop.ViewModels;

/// <summary>Discover: the filter builder or Lucene, the histogram and the documents.</summary>
public sealed partial class ElasticsearchViewModel
{
    private const int PageSize = 25;
    private const int BucketCount = 60;
    private const int MaxResultWindow = 10_000;

    private static readonly TimeSpan?[] RangeSpans =
        [TimeSpan.FromMinutes(15), TimeSpan.FromHours(1), TimeSpan.FromHours(24), TimeSpan.FromDays(7), null];

    private static readonly JsonSerializerOptions FilterJsonOptions = new(JsonSerializerDefaults.Web);

    /// <summary>What the user chose for each index, kept while the app runs.</summary>
    private readonly Dictionary<string, EsChoices> _choiceDictionary = new(StringComparer.Ordinal);
    private readonly List<EsHitDto> _hitList = [];
    private string _choiceKey = "";
    private bool _isFilterMode;
    private bool _isOrLogic;
    private string _luceneText = "";
    private int _rangeIndex = 4;
    private string _dateField = "";
    private EsTimeRange? _zoomRange;
    private int _from;
    private long _total;
    private bool _isSearching;
    private int _searchRequest;
    private string _documentsError = "";
    private string _histogramError = "";
    private EsDocumentRow? _openDocumentRow;

    public ObservableCollection<EsFilterRow> Filters { get; } = [];
    public ObservableCollection<EsFieldOption> Fields { get; } = [];
    public ObservableCollection<string> Columns { get; } = [];
    public ObservableCollection<EsDocumentRow> Documents { get; } = [];
    public ObservableCollection<EsBucketBar> Buckets { get; } = [];
    public ObservableCollection<string> DateFields { get; } = [];

    public IReadOnlyList<string> RangeChoices { get; } = ["15m", "1h", "24h", "7d", "all time"];

    public bool IsFilterMode => _isFilterMode;

    public bool IsLuceneMode => !_isFilterMode;

    public bool IsAndLogic => !_isOrLogic;

    public bool IsOrLogic => _isOrLogic;

    public string LuceneText
    {
        get => _luceneText;
        set => this.RaiseAndSetIfChanged(ref _luceneText, value ?? "");
    }

    public int RangeIndex
    {
        get => _rangeIndex;
        set
        {
            if (value < 0 || value == _rangeIndex) return;
            _rangeIndex = value;
            this.RaisePropertyChanged();
            _ = RefreshAsync();
        }
    }

    public string DateField
    {
        get => _dateField;
        set
        {
            if (string.IsNullOrEmpty(value) || value == _dateField) return;
            _dateField = value;
            this.RaisePropertyChanged();
            _ = RefreshAsync();
        }
    }

    public bool HasDateFields => DateFields.Count > 0;

    public bool HasNoDateFields => _detailDto is not null && !HasDateFields;

    public bool HasManyDateFields => DateFields.Count > 1;

    public bool IsZoomed => _zoomRange is not null;

    public bool IsSearching
    {
        get => _isSearching;
        private set
        {
            this.RaiseAndSetIfChanged(ref _isSearching, value);
            RaiseResults();
        }
    }

    public string DocumentsError => _documentsError;

    public bool HasDocumentsError => _documentsError.Length > 0;

    public string HistogramText => _histogramError.Length > 0 ? _histogramError
        : HasDateFields && !IsSearching && Buckets.Count == 0 ? "no hits in range" : "";

    public bool HasHistogramText => HistogramText.Length > 0;

    public bool HasNoDocuments => !IsSearching && !HasDocumentsError && HasIndex && Documents.Count == 0;

    public string PageText => $"{_total} hits \u00b7 page {_from / PageSize + 1} of {Math.Max(1, (_total + PageSize - 1) / PageSize)}";

    public bool CanGoBack => _from > 0 && !IsSearching;

    public bool CanGoNext => _from + PageSize < _total && _from + 2 * PageSize <= MaxResultWindow && !IsSearching;

    public string FieldsText => Columns.Count > 0 ? $"{Columns.Count} fields" : "fields";

    public EsDocumentRow? OpenDocument
    {
        get => _openDocumentRow;
        private set
        {
            this.RaiseAndSetIfChanged(ref _openDocumentRow, value);
            this.RaisePropertyChanged(nameof(HasOpenDocument));
            this.RaisePropertyChanged(nameof(OpenDocumentText));
        }
    }

    public bool HasOpenDocument => _openDocumentRow is not null;

    public string OpenDocumentText => _openDocumentRow?.Source ?? "";

    public void ToggleDocument(EsDocumentRow row) => OpenDocument = ReferenceEquals(OpenDocument, row) ? null : row;

    public Task SetFilterModeAsync(bool isFilter)
    {
        _isFilterMode = isFilter;
        this.RaisePropertyChanged(nameof(IsFilterMode));
        this.RaisePropertyChanged(nameof(IsLuceneMode));
        return RefreshAsync();
    }

    public Task SetLogicAsync(bool isOr)
    {
        _isOrLogic = isOr;
        this.RaisePropertyChanged(nameof(IsAndLogic));
        this.RaisePropertyChanged(nameof(IsOrLogic));
        return RefreshAsync();
    }

    public void AddFilter() => Filters.Add(new EsFilterRow([.. Fields.Select(field => field.Name)]));

    public Task RemoveFilterAsync(EsFilterRow row)
    {
        Filters.Remove(row);
        return RefreshAsync();
    }

    public Task ZoomAsync(EsBucketBar bar)
    {
        _zoomRange = new EsTimeRange(bar.Start, bar.End);
        this.RaisePropertyChanged(nameof(IsZoomed));
        return RefreshAsync();
    }

    public Task ClearZoomAsync()
    {
        _zoomRange = null;
        this.RaisePropertyChanged(nameof(IsZoomed));
        return RefreshAsync();
    }

    /// <summary>Reads the histogram and the first page of documents again.</summary>
    public async Task RefreshAsync()
    {
        if (_connectionDto is not { } connection || !HasIndex) return;
        var request = ++_searchRequest;
        var index = _indexName;
        var query = Envelope();
        IsSearching = true;
        var histogramTask = HasDateFields ? _apiClient.GetEsHistogramAsync(connection.Id, query, BucketCount) : null;
        var documentsTask = _apiClient.GetEsDocumentsAsync(connection.Id, query, 0, PageSize);
        var histogram = histogramTask is null ? null : await histogramTask;
        var documents = await documentsTask;
        if (request != _searchRequest || index != _indexName) return;

        Buckets.Clear();
        _histogramError = "";
        if (histogram is not null)
        {
            if (histogram.IsSuccess && histogram.Value is { Buckets: { } buckets }) ShowBuckets(buckets);
            else _histogramError = histogram.Describe("The histogram failed");
        }

        ShowDocuments(documents, 0);
        IsSearching = false;
    }

    public async Task GoToPageAsync(int step)
    {
        if (_connectionDto is not { } connection || !HasIndex) return;
        var from = Math.Max(0, _from + step * PageSize);
        var request = ++_searchRequest;
        IsSearching = true;
        var documents = await _apiClient.GetEsDocumentsAsync(connection.Id, Envelope(), from, PageSize);
        if (request != _searchRequest) return;
        ShowDocuments(documents, from);
        IsSearching = false;
    }

    private Dictionary<string, string> Envelope()
    {
        var query = new Dictionary<string, string> { ["index"] = _indexName };
        // An index without a date field cannot be ranged: naming one would be refused.
        if (HasDateFields)
        {
            query["field"] = _dateField;
            var now = DateTimeOffset.UtcNow;
            var range = _zoomRange ?? (RangeSpans[_rangeIndex] is { } span ? new EsTimeRange(now - span, now) : null);
            if (range is { } bounds)
            {
                query["start"] = bounds.Start.UtcDateTime.ToString("O", CultureInfo.InvariantCulture);
                query["end"] = bounds.End.UtcDateTime.ToString("O", CultureInfo.InvariantCulture);
            }
        }

        if (!_isFilterMode)
        {
            query["q"] = LuceneText.Trim();
            return query;
        }

        var rows = Filters.Where(row => row.IsComplete)
            .Select(row => new { field = row.Field, op = row.Operator, value = row.HasValue ? row.Value : null })
            .ToList();
        if (rows.Count > 0) query["filters"] = JsonSerializer.Serialize(rows, FilterJsonOptions);
        if (Filters.Count > 0) query["logic"] = _isOrLogic ? "or" : "and";
        return query;
    }

    private void ShowBuckets(List<EsBucketDto> buckets)
    {
        var max = Math.Max(1, buckets.Select(bucket => bucket.DocCount).DefaultIfEmpty().Max());
        for (var position = 0; position < buckets.Count; position++)
        {
            var bucket = buckets[position];
            var end = position + 1 < buckets.Count ? buckets[position + 1].KeyMs : bucket.KeyMs + 3_600_000;
            Buckets.Add(new EsBucketBar(
                DateTimeOffset.FromUnixTimeMilliseconds(bucket.KeyMs),
                DateTimeOffset.FromUnixTimeMilliseconds(end),
                bucket.DocCount,
                Math.Max(2, 80d * bucket.DocCount / max)));
        }
    }

    /// <summary>A failed page keeps the documents on screen and says why.</summary>
    private void ShowDocuments(ApiResult<EsSearchDto> result, int from)
    {
        if (!result.IsSuccess || result.Value is not { Hits: { } hits } page)
        {
            _documentsError = result.Describe("The documents failed to load");
            return;
        }

        _documentsError = "";
        _from = from;
        _total = page.Total;
        _hitList.Clear();
        _hitList.AddRange(hits);
        ShowColumns();
    }

    private void ShowColumns()
    {
        var chosen = Fields.Where(field => field.IsChosen).Select(field => field.Name).ToList();
        Columns.Clear();
        Columns.Add("_id");
        foreach (var name in chosen) Columns.Add(name);
        OpenDocument = null;
        Documents.Clear();
        foreach (var hit in _hitList)
        {
            Documents.Add(new EsDocumentRow(hit.Id, [hit.Id, .. chosen.Select(name => EsText.Cell(hit.Source, name))], EsText.Indented(hit.Source)));
        }

        RaiseResults();
    }

    private void ShowFields(EsIndexDetailDto? detail)
    {
        Fields.Clear();
        DateFields.Clear();
        if (detail is null)
        {
            Columns.Clear();
            Documents.Clear();
            Buckets.Clear();
            _hitList.Clear();
            OpenDocument = null;
        }
        else
        {
            var names = EsText.FieldNames(detail.Mappings);
            var saved = _choiceDictionary.GetValueOrDefault(_choiceKey)?.Columns;
            var chosen = saved ?? [.. EsText.ScalarFieldNames(detail.Mappings).Take(6)];
            foreach (var name in names) Fields.Add(new EsFieldOption(name, chosen.Contains(name), ShowColumns));
            foreach (var name in EsText.DateFieldNames(detail.Mappings)) DateFields.Add(name);
        }

        _dateField = DateFields.FirstOrDefault() ?? "";
        this.RaisePropertyChanged(nameof(DateField));
        RaiseResults();
    }

    private void RememberChoices()
    {
        if (_choiceKey.Length == 0) return;
        var columns = Fields.Count > 0
            ? Fields.Where(field => field.IsChosen).Select(field => field.Name).ToList()
            : _choiceDictionary.GetValueOrDefault(_choiceKey)?.Columns;
        _choiceDictionary[_choiceKey] = new EsChoices(_isFilterMode, _isOrLogic, _luceneText, _rangeIndex, [.. Filters], columns);
    }

    private void RestoreChoices()
    {
        _choiceKey = HasIndex ? $"{_connectionDto?.Id}:{_indexName}" : "";
        var choices = _choiceDictionary.GetValueOrDefault(_choiceKey);
        _isFilterMode = choices?.IsFilterMode ?? false;
        _isOrLogic = choices?.IsOrLogic ?? false;
        LuceneText = choices?.Lucene ?? "";
        _rangeIndex = choices?.RangeIndex ?? 4;
        Filters.Clear();
        foreach (var row in choices?.Filters ?? []) Filters.Add(row);
        _zoomRange = null;
        _searchRequest++;
        _from = 0;
        _total = 0;
        _documentsError = "";
        _histogramError = "";
        IsSearching = false;
        foreach (var name in new[]
        {
            nameof(IsFilterMode), nameof(IsLuceneMode), nameof(IsAndLogic), nameof(IsOrLogic), nameof(RangeIndex), nameof(IsZoomed)
        })
        {
            this.RaisePropertyChanged(name);
        }
    }

    private void RaiseResults()
    {
        foreach (var name in new[]
        {
            nameof(HasDateFields), nameof(HasNoDateFields), nameof(HasManyDateFields), nameof(DocumentsError), nameof(HasDocumentsError),
            nameof(HistogramText), nameof(HasHistogramText), nameof(HasNoDocuments), nameof(PageText), nameof(CanGoBack),
            nameof(CanGoNext), nameof(FieldsText)
        })
        {
            this.RaisePropertyChanged(name);
        }
    }
}
