using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Avalonia.Threading;
using Eling.Desktop.Formatting;
using Eling.Desktop.Models;
using Eling.Desktop.Services;
using Microsoft.Extensions.Logging;
using ReactiveUI;
using ReactiveUI.Reactive;

namespace Eling.Desktop.ViewModels;

/// <summary>
/// The Docs page: the documents of the chosen workspaces, a reader, new and deleted documents
/// and a rescan. The dashboard's page is the reference.
/// </summary>
public sealed class DocsViewModel : ViewModelBase, IDisposable
{
    private const int PageSize = 50;
    private const string AllTopics = "All topics";

    private readonly ElingApiClient _api;
    private readonly ILogger<DocsViewModel> _logger;
    private SseStream? _stream;
    private DocRow? _openRow;
    private DocRow? _deleteRow;
    private DocReadDto? _detailDto;
    private string _topicText = "";
    private string _previewText = "";
    private string _sourceText = "";
    private string _detailErrorText = "";
    private string _draftErrorText = "";
    private int _offsetCount;
    private int _totalCount;
    private int _listNumber;
    private int _detailNumber;
    private bool _isLoaded;
    private bool _isLoading;
    private bool _isRescanning;
    private bool _isSaving;
    private bool _isCreating;
    private bool _isConnected;
    private bool _isStreamLost;

    public DocsViewModel(
        ElingApiClient api,
        ElingInstance instance,
        DesktopSettingsStore settingsStore,
        ILogger<DocsViewModel> logger)
    {
        _api = api;
        _logger = logger;
        Scope = new WorkspaceScopeViewModel(api, instance, settingsStore, logger);
        Scope.SelectionChanged += OnFilterChanged;
        Kind = new ChoiceGroupViewModel(
            "Kind",
            [new("All", "Every kind"), new("Spec", "Specs"), new("Plan", "Plans"), new("Doc", "Docs"), new("Scratch", "Scratch notes")],
            OnFilterChanged);
        Sort = new ChoiceGroupViewModel(
            "Sort",
            [new("Name", "Sort by name"), new("Path", "Sort by path"), new("Kind", "Sort by kind"), new("Status", "Sort by status"), new("Order", "Sort by order"), new("Updated", "Sort by last change")],
            OnFilterChanged,
            isReversible: true);
        ViewMode = new ChoiceGroupViewModel(
            "Content view mode",
            [new("Preview", "Show the formatted text"), new("Source", "Show the file as it is")],
            () => this.RaisePropertyChanged(nameof(IsPreview)));
    }

    public ObservableCollection<DocRow> Rows { get; } = [];
    public ObservableCollection<string> TopicChoices { get; } = [AllTopics];
    public ObservableCollection<DocSectionRow> Sections { get; } = [];
    public ObservableCollection<DocReferenceRow> References { get; } = [];

    /// <summary>The workspaces to show the documents of.</summary>
    public WorkspaceScopeViewModel Scope { get; }

    public ChoiceGroupViewModel Kind { get; }
    public ChoiceGroupViewModel Sort { get; }
    public ChoiceGroupViewModel ViewMode { get; }
    public DocDraftViewModel Draft { get; } = new();
    public ControlMessage Message { get; } = new();

    public string Topic
    {
        get => _topicText;
        set
        {
            if (_topicText == (value ?? "")) return;
            this.RaiseAndSetIfChanged(ref _topicText, value ?? "");
            this.RaisePropertyChanged(nameof(TopicChoice));
            OnFilterChanged();
        }
    }

    /// <summary>The topic box of the list. It reports nothing while its entries are replaced, which must not clear the filter.</summary>
    public string? TopicChoice
    {
        get => TopicChoices.FirstOrDefault(topic => topic == Topic);
        set
        {
            if (value is null) return;
            Topic = value == AllTopics ? "" : value;
            this.RaisePropertyChanged();
        }
    }

    public bool HasTopics => TopicChoices.Count > 1;
    public string CountText => $"{Rows.Count} of {_totalCount}";
    public bool IsEmpty => _isLoaded && !IsLoading && Rows.Count == 0;
    public string EmptyText => _totalCount > 0 ? "No documents match this filter." : "No documents found.";
    public bool HasPages => _totalCount > PageSize || _offsetCount > 0;
    public string PageText => $"Page {(_offsetCount / PageSize) + 1}";
    public bool CanGoBack => _offsetCount > 0 && !IsLoading;
    public bool CanGoForward => Rows.Count >= PageSize && !IsLoading;

    public bool IsLoading
    {
        get => _isLoading;
        private set
        {
            this.RaiseAndSetIfChanged(ref _isLoading, value);
            ShowListState();
        }
    }

    public bool IsRescanning { get => _isRescanning; private set => this.RaiseAndSetIfChanged(ref _isRescanning, value); }

    public bool IsConnected
    {
        get => _isConnected;
        private set
        {
            this.RaiseAndSetIfChanged(ref _isConnected, value);
            this.RaisePropertyChanged(nameof(LiveText));
        }
    }

    public string LiveText => IsConnected ? "● Live" : "○ connecting";

    /// <summary>The document that is being read, if any.</summary>
    public DocRow? OpenRow
    {
        get => _openRow;
        private set
        {
            this.RaiseAndSetIfChanged(ref _openRow, value);
            this.RaisePropertyChanged(nameof(IsOpen));
            this.RaisePropertyChanged(nameof(IsReading));
        }
    }

    public bool IsCreating
    {
        get => _isCreating;
        private set
        {
            this.RaiseAndSetIfChanged(ref _isCreating, value);
            this.RaisePropertyChanged(nameof(IsOpen));
            this.RaisePropertyChanged(nameof(IsReading));
        }
    }

    public bool IsOpen => IsCreating || OpenRow is not null;
    public bool IsReading => !IsCreating && OpenRow is not null;
    public bool IsDetailLoading => OpenRow is not null && _detailDto is null && DetailError.Length == 0;
    public bool HasDetail => _detailDto is not null;

    public string DetailError
    {
        get => _detailErrorText;
        private set
        {
            this.RaiseAndSetIfChanged(ref _detailErrorText, value);
            this.RaisePropertyChanged(nameof(HasDetailError));
            this.RaisePropertyChanged(nameof(IsDetailLoading));
        }
    }

    public bool HasDetailError => DetailError.Length > 0;
    public bool IsPreview => ViewMode.Selected.Text == "Preview";
    public string PreviewText { get => _previewText; private set => this.RaiseAndSetIfChanged(ref _previewText, value); }
    public string SourceText { get => _sourceText; private set => this.RaiseAndSetIfChanged(ref _sourceText, value); }
    public bool HasContent => !string.IsNullOrWhiteSpace(_detailDto?.Content);
    public string NoContentText => _detailDto?.Content is null ? "Content not available for this document." : "This document is empty.";
    public string SectionsTitle => $"Sections ({Sections.Count})";
    public string ReferencesTitle => $"References ({References.Count})";
    public bool HasNoSections => HasDetail && Sections.Count == 0;
    public bool HasNoReferences => HasDetail && References.Count == 0;

    public bool IsSaving { get => _isSaving; private set => this.RaiseAndSetIfChanged(ref _isSaving, value); }

    public string DraftError
    {
        get => _draftErrorText;
        private set
        {
            this.RaiseAndSetIfChanged(ref _draftErrorText, value);
            this.RaisePropertyChanged(nameof(HasDraftError));
        }
    }

    public bool HasDraftError => DraftError.Length > 0;

    /// <summary>Where a new document goes: the one ticked workspace, else the backend's first one.</summary>
    public string SaveTargetText => DraftRoot is null
        ? "Saved in the first registered workspace. Select one workspace to choose another."
        : $"Saved in {Scope.Selected[0].Name}.";

    public DocRow? DeleteRow
    {
        get => _deleteRow;
        private set
        {
            this.RaiseAndSetIfChanged(ref _deleteRow, value);
            this.RaisePropertyChanged(nameof(IsDeleteAsked));
        }
    }

    public bool IsDeleteAsked => DeleteRow is not null;

    private string? DraftRoot => !Scope.IsAllSelected && Scope.SelectedRoots is [var only] ? only : null;

    /// <summary>The page is shown.</summary>
    public Task OpenAsync() => Task.WhenAll(Scope.LoadAsync(), RefreshAsync());

    /// <summary>Reads the list and the open document again.</summary>
    public async Task RefreshAsync()
    {
        await LoadAsync();
        await LoadDetailAsync();
    }

    public async Task LoadAsync()
    {
        var number = ++_listNumber;
        if (!Scope.IsAllSelected && Scope.SelectedRoots.Count == 0)
        {
            Show([], 0);
            IsLoading = false;
            return;
        }

        IsLoading = true;
        var result = await _api.GetDocsAsync(
            Scope.IsAllSelected ? [] : Scope.SelectedRoots,
            Kind.Selected.Text == "All" ? null : Kind.Selected.Text,
            Topic.Trim(),
            Sort.Selected.Text.ToLowerInvariant(),
            Sort.IsReversed ? "desc" : "asc",
            PageSize,
            _offsetCount);
        // A later load has replaced this one.
        if (number != _listNumber) return;
        IsLoading = false;
        if (result.Value is not { } list)
        {
            Message.Error(result.Failure == ApiFailure.Unsupported
                ? "Eling on this instance is too old for this page."
                : $"Could not load the documents. {result.Error}");
            return;
        }

        Message.Clear();
        var items = (list.Topics ?? []).SelectMany(group => group.Documents).ToList();
        if (items.Count == 0 && _offsetCount > 0)
        {
            _offsetCount = Math.Max(0, _offsetCount - PageSize);
            await LoadAsync();
            return;
        }

        Show(items, list.Total);
    }

    public Task PreviousPageAsync() => GoToAsync(Math.Max(0, _offsetCount - PageSize));

    public Task NextPageAsync() => GoToAsync(_offsetCount + PageSize);

    public async Task RescanAsync()
    {
        if (IsRescanning) return;
        IsRescanning = true;
        try
        {
            var result = await _api.ReindexDocsAsync();
            if (result.Failure != ApiFailure.None)
            {
                Message.Error($"Rescan failed. {result.Error}");
                return;
            }

            await RefreshAsync();
        }
        finally
        {
            IsRescanning = false;
        }
    }

    /// <summary>Opens a document; choosing the open one again keeps it open.</summary>
    public async Task SelectAsync(DocRow row)
    {
        IsCreating = false;
        if (OpenRow?.Id == row.Id && HasDetail) return;
        if (OpenRow is { } previous) previous.IsSelected = false;
        row.IsSelected = true;
        ClearDetail();
        OpenRow = row;
        this.RaisePropertyChanged(nameof(IsDetailLoading));
        await LoadDetailAsync();
    }

    public Task RetryDetailAsync()
    {
        DetailError = "";
        return LoadDetailAsync();
    }

    /// <summary>Shows the form for a new document, with what was typed before and not saved.</summary>
    public void NewDoc()
    {
        CloseDetail();
        this.RaisePropertyChanged(nameof(SaveTargetText));
        IsCreating = true;
    }

    /// <summary>Closes the reader. A draft is only dropped by <see cref="CancelDraft"/>.</summary>
    public void Close()
    {
        if (!IsCreating) CloseDetail();
    }

    public void CancelDraft()
    {
        if (IsSaving) return;
        Draft.Reset();
        DraftError = "";
        IsCreating = false;
    }

    public async Task SaveAsync()
    {
        if (IsSaving || !Draft.IsComplete) return;
        IsSaving = true;
        try
        {
            DraftError = "";
            var result = await _api.CreateDocAsync(Draft.ToRequest(), DraftRoot);
            if (result.Value is null)
            {
                DraftError = $"Save failed. {result.Error}";
                return;
            }

            Draft.Reset();
            IsCreating = false;
            await LoadAsync();
        }
        finally
        {
            IsSaving = false;
        }
    }

    public void AskDelete() => DeleteRow = OpenRow;

    public void CancelDelete() => DeleteRow = null;

    public async Task DeleteAsync()
    {
        if (DeleteRow is not { } row) return;
        DeleteRow = null;
        var result = await _api.ArchiveDocAsync(row.Id);
        if (result.Failure is not (ApiFailure.None or ApiFailure.NotFound))
        {
            Message.Error($"{row.Title} was not deleted. {result.Error}");
            return;
        }

        if (OpenRow?.Id == row.Id) CloseDetail();
        await LoadAsync();
    }

    /// <summary>Follows changes of the documents while the page is shown.</summary>
    public void StartLive()
    {
        if (_stream is not null) return;
        var stream = new SseStream(_api.BaseUrl, "api/events/docs", _logger, _api.HttpClientFactory);
        _stream = stream;
        stream.DataReceived += data => Dispatcher.UIThread.Post(() =>
        {
            if (ReferenceEquals(_stream, stream)) _ = OnEventAsync(data);
        });
        stream.StatusChanged += status => Dispatcher.UIThread.Post(() =>
        {
            if (ReferenceEquals(_stream, stream)) _ = OnStatusAsync(status == "connected");
        });
        stream.Start();
    }

    public void StopLive()
    {
        var stream = _stream;
        _stream = null;
        stream?.Dispose();
        IsConnected = false;
        _isStreamLost = false;
    }

    /// <summary>What changed while the stream was down is read when it is back.</summary>
    public Task OnStatusAsync(bool isConnected)
    {
        if (IsConnected && !isConnected) _isStreamLost = true;
        IsConnected = isConnected;
        if (!isConnected || !_isStreamLost) return Task.CompletedTask;
        _isStreamLost = false;
        return RefreshAsync();
    }

    /// <summary>One event: a topic name, or a frame with the topic and the workspace that changed.</summary>
    public Task OnEventAsync(string data)
    {
        var topic = data;
        string? root = null;
        if (data.StartsWith('{'))
        {
            try
            {
                using var frame = JsonDocument.Parse(data);
                if (frame.RootElement.TryGetProperty("topic", out var name)) topic = name.GetString() ?? "";
                if (frame.RootElement.TryGetProperty("workspace", out var workspace)) root = workspace.GetString();
            }
            catch (JsonException ex)
            {
                _logger.LogWarning(ex, "A docs event could not be read");
            }
        }

        var isShown = root is null || Scope.IsAllSelected || Scope.SelectedRoots.Contains(root, StringComparer.OrdinalIgnoreCase);
        return topic == "docs" && isShown ? RefreshAsync() : Task.CompletedTask;
    }

    public void Dispose()
    {
        StopLive();
        Scope.SelectionChanged -= OnFilterChanged;
        Scope.Dispose();
    }

    private void OnFilterChanged()
    {
        _offsetCount = 0;
        this.RaisePropertyChanged(nameof(SaveTargetText));
        _ = LoadAsync();
    }

    private Task GoToAsync(int offset)
    {
        _offsetCount = offset;
        return LoadAsync();
    }

    private void Show(List<DocItemDto> items, int total)
    {
        _isLoaded = true;
        _totalCount = total;
        var rows = items.Select(item => new DocRow(item)).ToList();
        if (!Rows.Select(row => (row.Item, row.TimeText).ToString()).SequenceEqual(rows.Select(row => (row.Item, row.TimeText).ToString())))
        {
            Rows.Clear();
            foreach (var row in rows) Rows.Add(row);
        }

        ShowTopics(items);
        ShowListState();
        if (OpenRow is not { } open) return;
        if (Rows.FirstOrDefault(row => row.Id == open.Id) is not { } next)
        {
            CloseDetail();
            return;
        }

        next.IsSelected = true;
        OpenRow = next;
    }

    private void ShowTopics(List<DocItemDto> items)
    {
        List<string> topics = [AllTopics, .. items.Select(item => item.Topic ?? "").Where(topic => topic.Length > 0).Distinct().Order()];
        if (TopicChoices.SequenceEqual(topics)) return;
        TopicChoices.Clear();
        foreach (var topic in topics) TopicChoices.Add(topic);
        this.RaisePropertyChanged(nameof(HasTopics));
        this.RaisePropertyChanged(nameof(TopicChoice));
    }

    private void ShowListState()
    {
        this.RaisePropertyChanged(nameof(CountText));
        this.RaisePropertyChanged(nameof(IsEmpty));
        this.RaisePropertyChanged(nameof(EmptyText));
        this.RaisePropertyChanged(nameof(HasPages));
        this.RaisePropertyChanged(nameof(PageText));
        this.RaisePropertyChanged(nameof(CanGoBack));
        this.RaisePropertyChanged(nameof(CanGoForward));
    }

    private async Task LoadDetailAsync()
    {
        if (OpenRow is not { } row) return;
        var number = ++_detailNumber;
        var result = await _api.GetDocAsync(row.Id);
        if (number != _detailNumber || OpenRow?.Id != row.Id) return;
        if (result.Value is { } detail)
        {
            DetailError = "";
            ShowDetail(detail);
        }
        else if (result.Failure == ApiFailure.NotFound)
        {
            ClearDetail();
            DetailError = "Document not found";
        }
        else if (!HasDetail)
        {
            DetailError = $"Failed to load document. {result.Error}";
        }
        else
        {
            Message.Error($"The open document could not be read again. {result.Error}");
        }
    }

    /// <summary>Only what differs is replaced, so that a live update keeps the reader where it is.</summary>
    private void ShowDetail(DocReadDto? detail)
    {
        _detailDto = detail;
        SourceText = detail?.Content ?? "";
        PreviewText = DocText.WithoutFrontMatter(SourceText);
        var sections = detail?.Sections ?? [];
        if (!Sections.Select(row => row.Section).SequenceEqual(sections))
        {
            Sections.Clear();
            foreach (var section in sections) Sections.Add(new DocSectionRow(section, detail!.Document.Kind));
        }

        var references = detail?.References ?? [];
        if (!References.Select(row => row.Reference).SequenceEqual(references))
        {
            References.Clear();
            foreach (var reference in references) References.Add(new DocReferenceRow(reference));
        }

        // The read answer knows more than the list, such as what replaced the document.
        if (detail is not null) OpenRow = new DocRow(detail.Document) { IsSelected = true };

        this.RaisePropertyChanged(nameof(HasDetail));
        this.RaisePropertyChanged(nameof(IsDetailLoading));
        this.RaisePropertyChanged(nameof(HasContent));
        this.RaisePropertyChanged(nameof(NoContentText));
        this.RaisePropertyChanged(nameof(SectionsTitle));
        this.RaisePropertyChanged(nameof(ReferencesTitle));
        this.RaisePropertyChanged(nameof(HasNoSections));
        this.RaisePropertyChanged(nameof(HasNoReferences));
    }

    private void ClearDetail()
    {
        _detailNumber++;
        DetailError = "";
        ShowDetail(null);
    }

    private void CloseDetail()
    {
        foreach (var row in Rows) row.IsSelected = false;
        ClearDetail();
        OpenRow = null;
        DeleteRow = null;
    }
}
