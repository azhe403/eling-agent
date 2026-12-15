using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Eling.Desktop.Models;
using Eling.Desktop.Services;
using Microsoft.Extensions.Logging;
using ReactiveUI;
using ReactiveUI.Reactive;

namespace Eling.Desktop.ViewModels;

/// <summary>
/// The Audit Trail page: the dashboard's audit-trail list, ported to Avalonia.
/// Both trails (changes, access) live in one machine-global store behind two
/// bounded read endpoints, so this page keeps the dashboard's filters - trail,
/// actor, action, date window - and its cursor paging. The "All" view fans out
/// to both endpoints and merges the pages newest-first.
/// </summary>
/// <remarks>
/// Paging keeps one cursor per trail instead of the dashboard's single
/// combined cursor: each trail's cursor is exclusive, so sending the older of
/// the two back to both trails would silently skip rows between them. Two
/// cursors cost nothing and show every row exactly once; the merged list also
/// de-duplicates by entry identity, because a trail's window can overlap
/// another page's at a boundary.
/// </remarks>
public class AuditTrailViewModel : ViewModelBase
{
    /// <summary>Rows per request, the same page size the dashboard asks for.</summary>
    private const int PageSize = 50;

    private const string AllTrail = "all";
    private const string ChangesTrail = "changes";
    private const string AccessTrail = "access";

    private readonly ElingApiClient _apiClient;
    private readonly ILogger<AuditTrailViewModel> _logger;
    private readonly HashSet<string> _seen = new(StringComparer.Ordinal);

    private string _trail = AllTrail;
    private string _actor = "";
    private string _action = "";
    private DateTimeOffset? _fromDate;
    private DateTimeOffset? _toDate;
    private string? _changesCursor;
    private string? _accessCursor;
    private bool _loading;
    private string _statusMessage = "";
    private bool _statusIsError;
    private int _requestSeq;

    public AuditTrailViewModel(
        ElingApiClient apiClient,
        ILogger<AuditTrailViewModel> logger)
    {
        _apiClient = apiClient;
        _logger = logger;

        // The dashboard's default window: the last seven days, day-granular.
        var now = DateTimeOffset.UtcNow;
        _fromDate = StartOfDayUtc(now).AddDays(-7);
        _toDate = now;

        RefreshCommand = ReactiveCommand.CreateFromTask(LoadAsync);
        ApplyFiltersCommand = ReactiveCommand.CreateFromTask(LoadAsync);
        LoadMoreCommand = ReactiveCommand.CreateFromTask(LoadMoreAsync);
        SetTrailCommand = ReactiveCommand.CreateFromTask<string>(SetTrailAsync);
    }

    public ObservableCollection<AuditRow> Items { get; } = [];

    public ReactiveCommand<System.Reactive.Unit, System.Reactive.Unit> RefreshCommand { get; }
    public ReactiveCommand<System.Reactive.Unit, System.Reactive.Unit> ApplyFiltersCommand { get; }
    public ReactiveCommand<System.Reactive.Unit, System.Reactive.Unit> LoadMoreCommand { get; }
    public ReactiveCommand<string, System.Reactive.Unit> SetTrailCommand { get; }

    /// <summary>Which trail the list reads: <c>all</c>, <c>changes</c> or <c>access</c>.</summary>
    public string Trail
    {
        get => _trail;
        private set
        {
            if (_trail == value) return;
            this.RaiseAndSetIfChanged(ref _trail, value);
            this.RaisePropertyChanged(nameof(AllTrailBackground));
            this.RaisePropertyChanged(nameof(ChangesTrailBackground));
            this.RaisePropertyChanged(nameof(AccessTrailBackground));
        }
    }

    public string Actor
    {
        get => _actor;
        set => this.RaiseAndSetIfChanged(ref _actor, value);
    }

    public string Action
    {
        get => _action;
        set => this.RaiseAndSetIfChanged(ref _action, value);
    }

    /// <summary>The window's first day; the request starts at its 00:00 UTC.</summary>
    public DateTimeOffset? FromDate
    {
        get => _fromDate;
        set => this.RaiseAndSetIfChanged(ref _fromDate, value);
    }

    /// <summary>The window's last day; the request ends at its 23:59:59.999 UTC.</summary>
    public DateTimeOffset? ToDate
    {
        get => _toDate;
        set => this.RaiseAndSetIfChanged(ref _toDate, value);
    }

    public string AllTrailBackground => TrailBackground(AllTrail);
    public string ChangesTrailBackground => TrailBackground(ChangesTrail);
    public string AccessTrailBackground => TrailBackground(AccessTrail);

    public bool Loading
    {
        get => _loading;
        private set => this.RaiseAndSetIfChanged(ref _loading, value);
    }

    public string StatusMessage
    {
        get => _statusMessage;
        private set
        {
            this.RaiseAndSetIfChanged(ref _statusMessage, value);
            this.RaisePropertyChanged(nameof(HasStatus));
        }
    }

    public bool HasStatus => !string.IsNullOrEmpty(StatusMessage);

    public bool StatusIsError
    {
        get => _statusIsError;
        private set
        {
            this.RaiseAndSetIfChanged(ref _statusIsError, value);
            this.RaisePropertyChanged(nameof(StatusForeground));
        }
    }

    public string StatusForeground => StatusIsError ? "#ef4444" : "#4ade80";

    public bool HasItems => Items.Count > 0;

    /// <summary>True while any trail in the current view still has an older page.</summary>
    public bool HasMore => _trail == AllTrail
        ? _changesCursor is not null || _accessCursor is not null
        : CursorFor(_trail) is not null;

    /// <summary>
    /// Reads the first page of the selected view, replacing the list. Called
    /// when the page opens, on every filter change, and by the live audit SSE
    /// event - so a burst of writes just re-reads the top of the window.
    /// </summary>
    public Task LoadAsync() => LoadPageAsync(reset: true);

    /// <summary>Appends the next page of every trail that still has one.</summary>
    public Task LoadMoreAsync() => HasMore ? LoadPageAsync(reset: false) : Task.CompletedTask;

    private async Task LoadPageAsync(bool reset)
    {
        // One read at a time: a live event during a load is dropped rather than
        // racing the collection writes of the request already in flight.
        if (Loading) return;

        var seq = ++_requestSeq;
        Loading = true;
        try
        {
            if (!TryBuildWindow(out var from, out var to))
            {
                SetStatus("Pick both dates, from before to: the audit API only reads a bounded window.", true);
                return;
            }

            var trails = reset
                ? RequestedTrails()
                : RequestedTrails().Where(trail => CursorFor(trail) is not null).ToList();
            if (trails.Count == 0) return;

            var pages = await Task.WhenAll(trails.Select(trail => _apiClient.GetAuditEventsAsync(
                trail,
                Actor,
                Action,
                from,
                to,
                PageSize,
                reset ? null : CursorFor(trail))));
            if (seq != _requestSeq) return;

            var failed = trails.Where((_, index) => pages[index] is null).ToList();
            if (failed.Count > 0)
            {
                SetStatus($"Failed to load the audit trail ({string.Join(", ", failed)}).", true);
                return;
            }

            if (reset)
            {
                Items.Clear();
                _seen.Clear();
                _changesCursor = null;
                _accessCursor = null;
            }

            for (var index = 0; index < trails.Count; index++)
            {
                SetCursor(trails[index], pages[index]!.NextCursor);
            }

            foreach (var entry in pages
                         .Select(page => page!)
                         .SelectMany(page => page.Items)
                         .OrderByDescending(entry => entry.Timestamp))
            {
                if (_seen.Add(AuditRow.DedupKey(entry)))
                {
                    Items.Add(AuditRow.From(entry));
                }
            }

            this.RaisePropertyChanged(nameof(HasItems));
            this.RaisePropertyChanged(nameof(HasMore));
            SetStatus(
                Items.Count == 0
                    ? "No entries in this window. Widen the dates or clear the filters."
                    : $"{Items.Count} {(Items.Count == 1 ? "entry" : "entries")} in this window.",
                false);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to load the audit trail");
            if (seq == _requestSeq)
            {
                SetStatus($"Failed to load the audit trail: {ex.Message}", true);
            }
        }
        finally
        {
            if (seq == _requestSeq)
            {
                Loading = false;
            }
        }
    }

    private async Task SetTrailAsync(string trail)
    {
        if (_trail == trail) return;
        Trail = trail;
        await LoadAsync();
    }

    private IReadOnlyList<string> RequestedTrails() =>
        _trail == AllTrail ? [ChangesTrail, AccessTrail] : [_trail];

    private string? CursorFor(string trail) => trail == ChangesTrail ? _changesCursor : _accessCursor;

    private void SetCursor(string trail, string? cursor)
    {
        if (trail == ChangesTrail) _changesCursor = cursor;
        else _accessCursor = cursor;
    }

    /// <summary>
    /// The request window as ISO-8601 UTC: start of the from-day to the end of
    /// the to-day, the same day-granular range the dashboard's picker commits.
    /// </summary>
    private bool TryBuildWindow(out string from, out string to)
    {
        from = to = "";
        if (FromDate is not { } fromDate || ToDate is not { } toDate)
        {
            return false;
        }

        var lower = StartOfDayUtc(fromDate);
        var upper = EndOfDayUtc(toDate);
        if (upper < lower)
        {
            return false;
        }

        from = lower.ToString("O", CultureInfo.InvariantCulture);
        to = upper.ToString("O", CultureInfo.InvariantCulture);
        return true;
    }

    private static DateTimeOffset StartOfDayUtc(DateTimeOffset value) =>
        new DateTimeOffset(value.Year, value.Month, value.Day, 0, 0, 0, TimeSpan.Zero);

    private static DateTimeOffset EndOfDayUtc(DateTimeOffset value) =>
        new DateTimeOffset(value.Year, value.Month, value.Day, 23, 59, 59, TimeSpan.Zero).AddMilliseconds(999);

    private string TrailBackground(string key) => _trail == key ? "#27272a" : "Transparent";

    private void SetStatus(string message, bool isError)
    {
        StatusIsError = isError;
        StatusMessage = message;
    }
}
