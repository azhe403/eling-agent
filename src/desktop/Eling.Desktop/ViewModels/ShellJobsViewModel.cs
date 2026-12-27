using Avalonia.Controls.Primitives;
using Avalonia.Media;
using Avalonia.Threading;
using System.Text.RegularExpressions;
using System.Text.Json;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using Eling.Desktop.Models;
using Eling.Desktop.Services;
using Microsoft.Extensions.Logging;
using ReactiveUI;
using ReactiveUI.Reactive;

namespace Eling.Desktop.ViewModels;

/// <summary>
/// The Shell Jobs page: the global job registry, the selected job's log, and
/// the per-job restart policy the supervisor follows. The dashboard card is
/// the reference. The policy is saved on its own request the moment it is
/// picked, so a running job picks it up without a restart.
/// </summary>
public class ShellJobsViewModel : ViewModelBase, IDisposable
{
    private static readonly string[] SortKeys = ["name", "workspace", "status", "started"];
    private string _logQuery = "";
    private bool _isWrapped = true;
    private bool _isPaused;
    private readonly ElingApiClient _apiClient;
    private readonly ILogger<ShellJobsViewModel> _logger;
    private readonly List<ShellJobRow> _allJobs = [];
    private readonly JobHealthProbe _healthProbe;
    private JobHealth? _health;

    private Avalonia.Threading.DispatcherTimer? _refreshTimer;
    private bool _refreshing;
    private int _refreshFailures;
    private string? _refreshErrorMessage;
    private readonly DesktopSettingsStore? _settingsStore;
    private bool _askBeforeRestart;
    private bool _dontAskAgain;
    private ShellJobRow? _pendingRestart;
    private bool _applyingPolicy;
    private ShellJobRow? _selectedJob;
    private ShellJobPolicyOption? _selectedPolicy;
    private string _query = "";
    private string _logText = "";
    private const int MaxLogLines = 2_000;
    private readonly List<string> _logLineList = [];
    private SseStream? _logStream;
    private string? _streamedJobId;
    private string? _endedJobId;
    private bool _isLive;
    private bool _isFollowing = true;
    private bool _loading;
    private bool _busy;
    private string _statusMessage = "";
    private bool _statusIsError;

    public ShellJobsViewModel(
        ElingApiClient apiClient,
        ILogger<ShellJobsViewModel> logger,
        DesktopSettingsStore? settingsStore = null,
        JobHealthProbe? healthProbe = null,
        ElingInstance? instance = null)
    {
        Scope = new WorkspaceScopeViewModel(apiClient, instance ?? new ElingInstance("local", "This PC", null), settingsStore, logger);
        Scope.SelectionChanged += RebuildFilteredList;
        Sort = new ChoiceGroupViewModel(
            "Sort jobs",
            [
                new("Name", "The command line, A to Z"),
                new("Workspace", "The folder the job ran in, A to Z"),
                new("Status", "Running first, then Exited, Stopped and Lost"),
                new("Started", "When the job started, newest first")
            ],
            () => _ = LoadAsync(),
            isReversible: true);
        _apiClient = apiClient;
        _logger = logger;
        _settingsStore = settingsStore;
        _healthProbe = healthProbe ?? new JobHealthProbe();
        _askBeforeRestart = settingsStore?.GetAskBeforeRestart() ?? true;

        RefreshCommand = ReactiveCommand.CreateFromTask(LoadAsync);
        StopCommand = ReactiveCommand.CreateFromTask(StopAsync);
        RestartCommand = ReactiveCommand.CreateFromTask(RestartAsync);
        StartCommand = ReactiveCommand.CreateFromTask(RestartAsync);
        ForgetCommand = ReactiveCommand.CreateFromTask(ForgetAsync);
    }

    public ObservableCollection<ShellJobRow> Jobs { get; } = [];

    /// <summary>The workspaces to show the jobs of.</summary>
    public WorkspaceScopeViewModel Scope { get; }

    /// <summary>The order of the list; the backend sorts.</summary>
    public ChoiceGroupViewModel Sort { get; }

    public ReactiveCommand<System.Reactive.Unit, System.Reactive.Unit> StartCommand { get; }

    public bool CanStart => SelectedJob is { IsRunning: false } && !Busy;

    public string EmptyText => Jobs.Count > 0 ? ""
        : _allJobs.Count == 0 ? "No jobs yet. Start one from chat with shell_job_start."
        : _allJobs.Any(IsInScope) ? "No job matches the search."
        : "No jobs in the selected workspaces.";

    /// <summary>Only the lines with this text are shown.</summary>
    public string LogQuery
    {
        get => _logQuery;
        set
        {
            this.RaiseAndSetIfChanged(ref _logQuery, value ?? "");
            ShowLog();
        }
    }

    public string LogMatchText => LogQuery.Length == 0 ? ""
        : $"{_logLineList.Count(IsMatch)} of {_logLineList.Count} lines";

    public bool IsWrapped { get => _isWrapped; private set => this.RaiseAndSetIfChanged(ref _isWrapped, value); }

    /// <summary>A paused log takes no new lines.</summary>
    public bool IsPaused { get => _isPaused; private set => this.RaiseAndSetIfChanged(ref _isPaused, value); }

    public TextWrapping LogWrapping => IsWrapped ? TextWrapping.Wrap : TextWrapping.NoWrap;

    public ScrollBarVisibility LogScrollBar => IsWrapped ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto;

    public void ToggleWrap()
    {
        IsWrapped = !IsWrapped;
        this.RaisePropertyChanged(nameof(LogWrapping));
        this.RaisePropertyChanged(nameof(LogScrollBar));
    }

    public void TogglePause()
    {
        IsPaused = !IsPaused;
        FollowSelected();
    }

    public void ToggleFollowing() => IsFollowing = !IsFollowing;

    public void Dispose()
    {
        StopLiveRefresh();
        Scope.SelectionChanged -= RebuildFilteredList;
        Scope.Dispose();
    }

    public IReadOnlyList<ShellJobPolicyOption> Policies => ShellJobRow.PolicyOptions;

    public ReactiveCommand<System.Reactive.Unit, System.Reactive.Unit> RefreshCommand { get; }
    public ReactiveCommand<System.Reactive.Unit, System.Reactive.Unit> StopCommand { get; }
    public ReactiveCommand<System.Reactive.Unit, System.Reactive.Unit> RestartCommand { get; }
    public ReactiveCommand<System.Reactive.Unit, System.Reactive.Unit> ForgetCommand { get; }

    /// <summary>The policy save in flight, so callers can await it.</summary>
    public Task? PendingPolicySave { get; private set; }

    /// <summary>The log read in flight, so callers can await it.</summary>
    public Task? PendingLogLoad { get; private set; }

    public ShellJobRow? SelectedJob
    {
        get => _selectedJob;
        set
        {
            if (ReferenceEquals(_selectedJob, value)) return;
            var previousId = _selectedJob?.Id;
            this.RaiseAndSetIfChanged(ref _selectedJob, value);
            this.RaisePropertyChanged(nameof(HasSelection));
            this.RaisePropertyChanged(nameof(SelectedCommand));
            this.RaisePropertyChanged(nameof(CanStop));
            this.RaisePropertyChanged(nameof(CanRestart));
            this.RaisePropertyChanged(nameof(CanStart));
            SyncPolicyToSelection();
            Health = null;
            if (value is not null)
            {
                _ = ProbeHealthAsync(value);
            }

            if (value is not null && value.Id != previousId)
            {
                IsFollowing = true;
                _endedJobId = null;
                _logLineList.Clear();
                LogText = "";
                PendingLogLoad = LoadLogAsync(value);
            }
            else if (value is null)
            {
                _logLineList.Clear();
                LogText = "";
            }

            FollowSelected();
        }
    }

    /// <summary>
    /// The dropdown's value. Picking an option saves it for the selected job;
    /// the selection itself is pushed into the dropdown without saving.
    /// </summary>
    public ShellJobPolicyOption? SelectedPolicy
    {
        get => _selectedPolicy;
        set
        {
            if (ReferenceEquals(_selectedPolicy, value)) return;
            this.RaiseAndSetIfChanged(ref _selectedPolicy, value);
            if (_applyingPolicy || value is null || SelectedJob is not { } job) return;
            if (string.Equals(job.RestartPolicy, value.Value, StringComparison.Ordinal)) return;
            PendingPolicySave = SavePolicyAsync(job, value.Value);
        }
    }

    public string Query
    {
        get => _query;
        set
        {
            if (_query == value) return;
            this.RaiseAndSetIfChanged(ref _query, value);
            RebuildFilteredList();
        }
    }

    public string LogText
    {
        get => _logText;
        private set => this.RaiseAndSetIfChanged(ref _logText, value);
    }

    /// <summary>The log view keeps the newest line in sight. Scrolling up turns it off.</summary>
    public bool IsFollowing { get => _isFollowing; set => this.RaiseAndSetIfChanged(ref _isFollowing, value); }

    public bool Loading
    {
        get => _loading;
        private set
        {
            this.RaiseAndSetIfChanged(ref _loading, value);
            this.RaisePropertyChanged(nameof(IsIdle));
        }
    }

    public bool Busy
    {
        get => _busy;
        private set
        {
            this.RaiseAndSetIfChanged(ref _busy, value);
            this.RaisePropertyChanged(nameof(IsIdle));
            this.RaisePropertyChanged(nameof(CanStop));
            this.RaisePropertyChanged(nameof(CanRestart));
            this.RaisePropertyChanged(nameof(CanStart));
        }
    }

    public bool IsIdle => !Loading && !Busy;

    public bool HasSelection => SelectedJob is not null;

    /// <summary>The endpoint or log health badge; null when nothing is wrong.</summary>
    public JobHealth? Health
    {
        get => _health;
        private set
        {
            if (Equals(_health, value)) return;
            this.RaiseAndSetIfChanged(ref _health, value);
            this.RaisePropertyChanged(nameof(HasHealthBadge));
            this.RaisePropertyChanged(nameof(HealthLabel));
            this.RaisePropertyChanged(nameof(HealthForeground));
        }
    }

    public bool HasHealthBadge => Health is not null;

    public string HealthLabel => Health?.Label ?? "";

    public string HealthForeground => Health?.Kind switch
    {
        "ok" => "#34d399",
        "non-2xx" => "#f59e0b",
        _ => "#ef4444"
    };

    public bool CanStop => SelectedJob is { IsRunning: true } && !Busy;

    public bool CanRestart => SelectedJob is not null && !Busy;

    /// <summary>
    /// Whether Start/Restart ask first. Persisted in the desktop settings, and
    /// the toolbar checkbox is the way back, so it is never a trap.
    /// </summary>
    public bool AskBeforeRestart
    {
        get => _askBeforeRestart;
        private set
        {
            if (_askBeforeRestart == value) return;
            this.RaiseAndSetIfChanged(ref _askBeforeRestart, value);
            _settingsStore?.SetAskBeforeRestart(value);
        }
    }

    public void ToggleAskBeforeRestart() => AskBeforeRestart = !AskBeforeRestart;

    /// <summary>Ticked in the confirmation strip; forgets the question after this restart.</summary>
    public bool DontAskAgain
    {
        get => _dontAskAgain;
        set => this.RaiseAndSetIfChanged(ref _dontAskAgain, value);
    }

    /// <summary>The restart waiting for confirmation, or null when nothing is pending.</summary>
    public ShellJobRow? PendingRestart
    {
        get => _pendingRestart;
        private set
        {
            if (ReferenceEquals(_pendingRestart, value)) return;
            this.RaiseAndSetIfChanged(ref _pendingRestart, value);
            this.RaisePropertyChanged(nameof(HasPendingRestart));
            this.RaisePropertyChanged(nameof(PendingRestartText));
            this.RaisePropertyChanged(nameof(PendingActionText));
        }
    }

    public bool HasPendingRestart => PendingRestart is not null;

    public string PendingRestartText => PendingRestart is { } job
        ? $"{PendingActionText} {job.Id}? The stored command runs again and side effects can repeat."
        : "";

    public string PendingActionText => PendingRestart is { IsRunning: false } ? "Start" : "Restart";

    /// <summary>Restart entry point for the row and the toolbar: asks unless told not to.</summary>
    public Task RequestRestart(ShellJobRow job)
    {
        if (AskBeforeRestart)
        {
            DontAskAgain = false;
            PendingRestart = job;
            return Task.CompletedTask;
        }

        return RestartRowAsync(job);
    }

    public async Task ConfirmRestartAsync()
    {
        if (PendingRestart is not { } job) return;
        if (DontAskAgain) AskBeforeRestart = false;
        PendingRestart = null;
        await RestartRowAsync(job);
    }

    public void CancelRestart() => PendingRestart = null;

    public string SelectedCommand => SelectedJob?.Command ?? "Select a job to see its log";

    public string Summary => Jobs.Count == 0
        ? "No jobs yet. Start one from chat with shell_job_start."
        : $"{Jobs.Count} job{(Jobs.Count == 1 ? "" : "s")} · {Jobs.Count(job => job.IsRunning)} running";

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

    /// <summary>
    /// The delay before the next list poll: fast while healthy, backing off
    /// while the backend cannot be reached.
    /// </summary>
    public TimeSpan RefreshInterval => _refreshFailures == 0
        ? TimeSpan.FromSeconds(2)
        : RefreshBackoff[Math.Min(_refreshFailures - 1, RefreshBackoff.Length - 1)];

    private static readonly TimeSpan[] RefreshBackoff =
    [
        TimeSpan.FromSeconds(2),
        TimeSpan.FromSeconds(5),
        TimeSpan.FromSeconds(10),
        TimeSpan.FromSeconds(30)
    ];

    /// <summary>Polls the registry while the page is visible: jobs end elsewhere.</summary>
    public void StartLiveRefresh()
    {
        _refreshTimer ??= CreateRefreshTimer();
        _refreshTimer.Interval = RefreshInterval;
        _refreshTimer.Start();
        _isLive = true;
        FollowSelected();
        // Returning to the page refreshes at once instead of waiting a tick.
        _ = RefreshTickAsync();
    }

    public void StopLiveRefresh()
    {
        _refreshTimer?.Stop();
        _isLive = false;
        StopLogStream();
    }

    private Avalonia.Threading.DispatcherTimer CreateRefreshTimer()
    {
        var timer = new Avalonia.Threading.DispatcherTimer { Interval = RefreshInterval };
        timer.Tick += async (_, _) => await RefreshTickAsync();
        return timer;
    }

    /// <summary>
    /// One poll of the list. On failure the delay backs off and the banner keeps
    /// the first message of the outage; the first success clears it and returns
    /// to the fast interval. Internal so tests drive it without the timer.
    /// </summary>
    public async Task RefreshTickAsync()
    {
        if (_refreshing) return;
        _refreshing = true;
        try
        {
            var ok = await RefreshAsync(silent: true);
            if (ok)
            {
                _refreshFailures = 0;
                if (_refreshErrorMessage is not null)
                {
                    _refreshErrorMessage = null;
                    if (StatusIsError) SetStatus("", false);
                }
            }
            else
            {
                _refreshFailures++;
                // Same message for the whole outage: a banner that changes on
                // every retry reads as if each one failed differently.
                if (_refreshErrorMessage is { } message
                    && (!StatusIsError || !string.Equals(StatusMessage, message, StringComparison.Ordinal)))
                {
                    SetStatus(message, true);
                }
            }

            if (_refreshTimer is not null)
            {
                _refreshTimer.Interval = RefreshInterval;
            }

            FollowSelected();
            // Without a stream the poll brings the new lines.
            if (_logStream is null && !IsPaused && SelectedJob is { IsRunning: true } job)
            {
                await LoadLogAsync(job);
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Shell Jobs refresh tick failed");
        }
        finally
        {
            _refreshing = false;
        }
    }

    public async Task LoadAsync() => await RefreshAsync(silent: false);

    private async Task<bool> RefreshAsync(bool silent)
    {
        if (!silent) Loading = true;
        try
        {
            var jobs = await _apiClient.GetShellJobsAsync(sortQuery: SortQuery());
            if (jobs is null)
            {
                if (silent) _refreshErrorMessage ??= "Failed to load shell jobs.";
                else SetStatus("Failed to load shell jobs.", true);
                return false;
            }

            ApplyJobs(jobs);
            return true;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to load shell jobs");
            if (silent) _refreshErrorMessage ??= $"Failed to load shell jobs: {ex.Message}";
            else SetStatus($"Failed to load shell jobs: {ex.Message}", true);
            return false;
        }
        finally
        {
            if (!silent) Loading = false;
        }
    }

    /// <summary>
    /// Upserts the fetched records into the row list in place, so a poll never
    /// replaces the object the list and the log are bound to.
    /// </summary>
    private void ApplyJobs(IReadOnlyList<ShellJobRecordDto> jobs)
    {
        var incoming = jobs.ToDictionary(job => job.Id, StringComparer.Ordinal);

        for (var i = _allJobs.Count - 1; i >= 0; i--)
        {
            var row = _allJobs[i];
            if (incoming.TryGetValue(row.Id, out var record))
            {
                row.Apply(record);
                incoming.Remove(row.Id);
            }
            else
            {
                _allJobs.RemoveAt(i);
                if (ReferenceEquals(SelectedJob, row))
                {
                    SelectedJob = null;
                }
            }
        }

        foreach (var record in jobs.Where(record => incoming.ContainsKey(record.Id)))
        {
            _allJobs.Add(new ShellJobRow(record));
        }

        // The rows follow the order of the answer.
        var order = jobs.Select(job => job.Id).ToList();
        _allJobs.Sort((left, right) => order.IndexOf(left.Id).CompareTo(order.IndexOf(right.Id)));

        RebuildFilteredList();
        this.RaisePropertyChanged(nameof(Summary));

        if (SelectedJob is not null && !Busy)
        {
            SyncPolicyToSelection();
        }
    }

    /// <summary>
    /// Reconciles the visible collection with the filter while keeping each
    /// row's identity: a selected job stays selected across polls.
    /// </summary>
    private void RebuildFilteredList()
    {
        var needle = Query.Trim().ToLowerInvariant();
        var matching = _allJobs
            .Where(job => IsInScope(job) && (needle.Length == 0 || job.SearchText.Contains(needle, StringComparison.Ordinal)))
            .ToList();

        for (var i = Jobs.Count - 1; i >= 0; i--)
        {
            if (!matching.Contains(Jobs[i]))
            {
                Jobs.RemoveAt(i);
            }
        }

        for (var i = 0; i < matching.Count; i++)
        {
            var at = Jobs.IndexOf(matching[i]);
            if (at < 0) Jobs.Insert(i, matching[i]);
            else if (at != i) Jobs.Move(at, i);
        }

        this.RaisePropertyChanged(nameof(EmptyText));
    }

    private bool IsInScope(ShellJobRow job)
    {
        if (Scope.IsAllSelected) return true;
        var directory = Comparable(job.Record.WorkingDirectory);
        return Scope.SelectedRoots.Select(Comparable).Any(root => directory == root || directory.StartsWith(root + "/", StringComparison.Ordinal));

        static string Comparable(string path) => path.Replace('\\', '/').TrimEnd('/').ToLowerInvariant();
    }

    private string SortQuery() =>
        $"?sort={SortKeys[Sort.Choices.ToList().IndexOf(Sort.Selected)]}&order={(Sort.IsReversed ? "desc" : "asc")}";

    private bool IsMatch(string line) => line.Contains(LogQuery, StringComparison.OrdinalIgnoreCase);

    private void ShowLog()
    {
        LogText = string.Join(Environment.NewLine, LogQuery.Length == 0 ? _logLineList : _logLineList.Where(IsMatch));
        this.RaisePropertyChanged(nameof(LogMatchText));
    }

    private void SyncPolicyToSelection()
    {
        var value = SelectedJob?.RestartPolicy ?? "Off";
        var option = SelectedJob is null
            ? null
            : ShellJobRow.PolicyOptions.FirstOrDefault(candidate => candidate.Value == value) ?? ShellJobRow.PolicyOptions[0];
        _applyingPolicy = true;
        try
        {
            SelectedPolicy = option;
        }
        finally
        {
            _applyingPolicy = false;
        }
    }

    private async Task SavePolicyAsync(ShellJobRow job, string policy)
    {
        Busy = true;
        try
        {
            var updated = await _apiClient.SetShellJobPolicyAsync(job.Id, policy);
            if (updated is null)
            {
                SetStatus($"Failed to set the restart policy for {job.Id}.", true);
                SyncPolicyToSelection();
                return;
            }

            job.Apply(updated);
            SetStatus($"Restart policy for {job.Id}: {job.PolicyLabel}.", false);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to save the restart policy for {Job}", job.Id);
            SetStatus($"Failed to set the restart policy: {ex.Message}", true);
            SyncPolicyToSelection();
        }
        finally
        {
            Busy = false;
        }
    }

    private async Task LoadLogAsync(ShellJobRow job)
    {
        try
        {
            var tail = await _apiClient.GetShellJobLogAsync(job.Id);
            // A slower answer for a job that is no longer selected must not
            // replace the visible log.
            if (!string.Equals(SelectedJob?.Id, job.Id, StringComparison.Ordinal)) return;
            if (tail is null)
            {
                LogText = "Failed to read the log.";
                return;
            }

            var body = string.Join(Environment.NewLine, tail.Lines.Select(StripAnsi));
            _logLineList.Clear();
            if (tail.Truncated) _logLineList.Add("… (older lines truncated)");
            _logLineList.AddRange(tail.Lines.Select(StripAnsi));
            ShowLog();
            // The endpoint, when the command names one, is the authority; the
            // log heuristic is the fallback for commands that serve nothing.
            if (JobHealthProbe.ParseTarget(job.Command) is null)
            {
                Health = JobHealthProbe.FromLog(body);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to read the log of {Job}", job.Id);
        }
    }

    /// <summary>
    /// One frame of the live log: the first one replaces the text, later ones add lines.
    /// A frame without lines says that the job has finished.
    /// </summary>
    public void OnLogFrame(string jobId, string data)
    {
        if (SelectedJob is not { } job || job.Id != jobId || !data.StartsWith('{')) return;
        try
        {
            using var frame = JsonDocument.Parse(data);
            if (!frame.RootElement.TryGetProperty("lines", out var lines))
            {
                _endedJobId = jobId;
                StopLogStream();
                return;
            }

            if (frame.RootElement.TryGetProperty("reset", out var reset) && reset.ValueKind == JsonValueKind.True)
            {
                _logLineList.Clear();
            }

            _logLineList.AddRange(lines.EnumerateArray().Select(line => StripAnsi(line.GetString() ?? "")));
            if (_logLineList.Count > MaxLogLines) _logLineList.RemoveRange(0, _logLineList.Count - MaxLogLines);
            ShowLog();
            if (JobHealthProbe.ParseTarget(job.Command) is null)
            {
                Health = JobHealthProbe.FromLog(string.Join(Environment.NewLine, _logLineList));
            }
        }
        catch (JsonException ex)
        {
            _logger.LogWarning(ex, "A log frame of job {Job} could not be read", jobId);
        }
    }

    /// <summary>Opens the live log of the selected job while the page is shown and the job runs.</summary>
    private void FollowSelected()
    {
        var job = _isLive && !IsPaused && SelectedJob is { IsRunning: true } running && running.Id != _endedJobId ? running : null;
        if (job?.Id == _streamedJobId) return;
        StopLogStream();
        if (job is null) return;
        var id = job.Id;
        var stream = new SseStream(_apiClient.BaseUrl, $"api/shell/jobs/{Uri.EscapeDataString(id)}/stream?tail=200", _logger, _apiClient.HttpClientFactory);
        _logStream = stream;
        _streamedJobId = id;
        stream.DataReceived += data => Dispatcher.UIThread.Post(() =>
        {
            if (ReferenceEquals(_logStream, stream)) OnLogFrame(id, data);
        });
        stream.Start();
    }

    private void StopLogStream()
    {
        var stream = _logStream;
        _logStream = null;
        _streamedJobId = null;
        stream?.Dispose();
    }

    private static string StripAnsi(string line) => line.Contains('\u001b') ? AnsiPattern.Replace(line, "") : line;

    private static readonly Regex AnsiPattern = new(@"\x1B(\[[0-?]*[ -/]*[@-~]|\][^\x07\x1B]*(\x07|\x1B\\))", RegexOptions.Compiled);

    /// <summary>Asks the job's own endpoint once per selection; never touches its status.</summary>
    private async Task ProbeHealthAsync(ShellJobRow job)
    {
        if (JobHealthProbe.ParseTarget(job.Command) is not { } target) return;
        try
        {
            var health = await _healthProbe.ProbeAsync(target);
            if (string.Equals(SelectedJob?.Id, job.Id, StringComparison.Ordinal))
            {
                Health = health;
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Shell job health probe failed for {Job}", job.Id);
        }
    }

    private Task StopAsync() => SelectedJob is { } job ? StopRowAsync(job) : Task.CompletedTask;

    private Task RestartAsync()
    {
        if (SelectedJob is { } job)
        {
            RequestRestart(job);
        }

        return Task.CompletedTask;
    }

    private Task ForgetAsync() => SelectedJob is { } job ? ForgetRowAsync(job) : Task.CompletedTask;

    /// <summary>Row actions: the same routes as the toolbar, for the row that was clicked.</summary>
    public async Task StopRowAsync(ShellJobRow job)
    {
        if (!job.IsRunning || Busy) return;
        Busy = true;
        try
        {
            var updated = await _apiClient.StopShellJobAsync(job.Id);
            if (updated is null)
            {
                SetStatus($"Failed to stop {job.Id}.", true);
                return;
            }

            job.Apply(updated);
            SetStatus($"{job.Id} stopped.", false);
        }
        finally
        {
            Busy = false;
        }

        await LoadAsync();
    }

    public async Task RestartRowAsync(ShellJobRow job)
    {
        if (Busy) return;
        string? rerunId = null;
        Busy = true;
        try
        {
            var launched = await _apiClient.RestartShellJobAsync(job.Id);
            if (launched is null)
            {
                SetStatus($"Failed to restart {job.Id}.", true);
                return;
            }

            // Restart creates a new record and marks the old one Stopped, so
            // the list (not the selected row) is what shows the rerun.
            rerunId = launched.Id;
            SetStatus($"Restarted {job.Id}; the rerun is {launched.Id}.", false);
        }
        finally
        {
            Busy = false;
        }

        await LoadAsync();

        // The rerun is a new record: follow it so the policy dropdown shows
        // the configuration it inherited instead of the old, stopped row.
        if (rerunId is not null && Jobs.FirstOrDefault(row => row.Id == rerunId) is { } rerun)
        {
            SelectedJob = rerun;
        }
    }

    public async Task ForgetRowAsync(ShellJobRow job)
    {
        if (job.IsRunning || Busy) return;
        Busy = true;
        try
        {
            if (!await _apiClient.ForgetShellJobAsync(job.Id))
            {
                SetStatus($"Failed to forget {job.Id}.", true);
                return;
            }

            if (ReferenceEquals(SelectedJob, job))
            {
                SelectedJob = null;
            }

            SetStatus($"{job.Id} forgotten.", false);
        }
        finally
        {
            Busy = false;
        }

        await LoadAsync();
    }

    private void SetStatus(string message, bool isError)
    {
        StatusIsError = isError;
        StatusMessage = message;
    }
}
