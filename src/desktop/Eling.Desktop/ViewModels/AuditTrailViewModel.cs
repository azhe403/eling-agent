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
    private DateTime? _fromDate;
    private DateTime? _toDate;
    private DateTime? _appliedFromDate;
    private DateTime? _appliedToDate;
    private bool _isToDateChosen;
    private bool _isLive;
    private string? _changesCursor;
    private string? _accessCursor;
    private bool _loading;
    private string _statusMessage = "";
    private bool _statusIsError;
    private int _requestSeq;
    private string _appliedActor = "";
    private string _appliedAction = "";
    private bool _isReloadWanted;
    private AuditRow? _openRow;
    private IReadOnlyList<string> _actorOptionList = [];
    private IReadOnlyList<string> _actionOptionList = [];

    public AuditTrailViewModel(
        ElingApiClient apiClient,
        ILogger<AuditTrailViewModel> logger)
    {
        _apiClient = apiClient;
        _logger = logger;

        // The dashboard's default window: the last seven days, in local days.
        _fromDate = DateTime.Today.AddDays(-7);
        _toDate = DateTime.Today;

        RefreshCommand = ReactiveCommand.CreateFromTask(LoadAsync);
        LoadMoreCommand = ReactiveCommand.CreateFromTask(LoadMoreAsync);
        SetTrailCommand = ReactiveCommand.CreateFromTask<string>(SetTrailAsync);
    }

    public ObservableCollection<AuditRow> Items { get; } = [];

    public IReadOnlyList<string> ActorOptions { get => _actorOptionList; private set => this.RaiseAndSetIfChanged(ref _actorOptionList, value); }

    public IReadOnlyList<string> ActionOptions { get => _actionOptionList; private set => this.RaiseAndSetIfChanged(ref _actionOptionList, value); }

    /// <summary>The entry whose details are open, if any.</summary>
    public AuditRow? OpenRow
    {
        get => _openRow;
        private set
        {
            this.RaiseAndSetIfChanged(ref _openRow, value);
            this.RaisePropertyChanged(nameof(IsOpen));
        }
    }

    public bool IsOpen => OpenRow is not null;

    public void Open(AuditRow row) => OpenRow = row;

    public void Close() => OpenRow = null;

    /// <summary>The names the filters can match in the window. Optional: without them the fields still take text.</summary>
    public async Task LoadFiltersAsync()
    {
        if (!TryBuildWindow(out var from, out var to)) return;
        var result = await _apiClient.GetAuditFiltersAsync(_trail, from, to);
        if (result.Value is not { } values) return;
        ActorOptions = values.Actors;
        ActionOptions = values.Actions;
    }

    /// <summary>Reads again when a filter field was left with another value than the list shows.</summary>
    public Task CommitFiltersAsync() =>
        Actor.Trim() == _appliedActor && Action.Trim() == _appliedAction && FromDate == _appliedFromDate && ToDate == _appliedToDate
            ? Task.CompletedTask
            : LoadAsync();

    public ReactiveCommand<System.Reactive.Unit, System.Reactive.Unit> RefreshCommand { get; }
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
            this.RaisePropertyChanged(nameof(IsAllTrail));
            this.RaisePropertyChanged(nameof(IsChangesTrail));
            this.RaisePropertyChanged(nameof(IsAccessTrail));
        }
    }

    public string Actor
    {
        get => _actor;
        set => this.RaiseAndSetIfChanged(ref _actor, value ?? "");
    }

    public string Action
    {
        get => _action;
        set => this.RaiseAndSetIfChanged(ref _action, value ?? "");
    }

    /// <summary>The window's first day, a local date.</summary>
    public DateTime? FromDate
    {
        get => _fromDate;
        set => this.RaiseAndSetIfChanged(ref _fromDate, value);
    }

    /// <summary>The window's last day, a local date. Until the user picks one it is today.</summary>
    public DateTime? ToDate
    {
        get => _toDate;
        set
        {
            _isToDateChosen |= value != _toDate;
            this.RaiseAndSetIfChanged(ref _toDate, value);
        }
    }

    public bool IsAllTrail => _trail == AllTrail;
    public bool IsChangesTrail => _trail == ChangesTrail;
    public bool IsAccessTrail => _trail == AccessTrail;

    public bool IsLive
    {
        get => _isLive;
        private set
        {
            this.RaiseAndSetIfChanged(ref _isLive, value);
            this.RaisePropertyChanged(nameof(LiveText));
        }
    }

    public string LiveText => IsLive ? "Live" : "connecting";

    /// <summary>The state of the instance's event stream.</summary>
    public void SetStreamStatus(string status) => IsLive = status == "connected";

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

    public string StatusForeground => StatusIsError ? "#ef4444" : "#a1a1a1";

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
    public Task LoadAsync()
    {
        _appliedActor = Actor?.Trim() ?? "";
        _appliedAction = Action?.Trim() ?? "";
        if (!_isToDateChosen && _toDate != DateTime.Today)
        {
            _toDate = DateTime.Today;
            this.RaisePropertyChanged(nameof(ToDate));
        }

        _appliedFromDate = FromDate;
        _appliedToDate = ToDate;
        return LoadPageAsync(reset: true);
    }

    /// <summary>A live refresh keeps the applied filters: a half typed name is not one.</summary>
    public Task RefreshLiveAsync() => LoadPageAsync(reset: true);

    /// <summary>Appends the next page of every trail that still has one.</summary>
    public Task LoadMoreAsync() => HasMore ? LoadPageAsync(reset: false) : Task.CompletedTask;

    private async Task LoadPageAsync(bool reset)
    {
        // One read at a time, so the collection writes do not race. A new first
        // page is asked for again when the running read is done.
        if (Loading)
        {
            _isReloadWanted |= reset;
            return;
        }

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
                _appliedActor,
                _appliedAction,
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
                    : $"{Items.Count} {(Items.Count == 1 ? "entry" : "entries")}",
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

        if (_isReloadWanted)
        {
            _isReloadWanted = false;
            await LoadPageAsync(reset: true);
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

        // The picked days are local ones, from the first moment to the last.
        var lower = new DateTimeOffset(DateTime.SpecifyKind(fromDate.Date, DateTimeKind.Local));
        var upper = new DateTimeOffset(DateTime.SpecifyKind(toDate.Date.AddDays(1).AddMilliseconds(-1), DateTimeKind.Local));
        if (upper < lower)
        {
            return false;
        }

        from = lower.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);
        to = upper.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);
        return true;
    }

    private void SetStatus(string message, bool isError)
    {
        StatusIsError = isError;
        StatusMessage = message;
    }
}
