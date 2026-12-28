using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Media;
using Avalonia.Threading;
using Eling.Desktop.Models;
using Eling.Desktop.Services;
using Microsoft.Extensions.Logging;
using ReactiveUI;
using ReactiveUI.Reactive;

namespace Eling.Desktop.ViewModels;

/// <summary>
/// The Logs page: the rolling log file list, a filtered read of the selected
/// file, and a live tail over the /api/logs endpoints. The dashboard's Logs
/// page is the reference; this is its native equivalent.
/// </summary>
public class LogsViewModel : ViewModelBase, IDisposable
{
    /// <summary>The dashboard's live buffer bound; old lines fall off the top.</summary>
    private const int MaxBuffer = 10000;

    private const string DefaultStream = "backend";

    private readonly ElingApiClient _apiClient;
    private readonly ILogger<LogsViewModel> _logger;
    private readonly Func<string, LogTailStream> _tailFactory;
    private readonly Func<Action, bool> _uiDispatcher;

    private LogTailStream? _tail;
    private List<string> _historyLines = [];
    private HashSet<string> _historyBase = new(StringComparer.Ordinal);
    private int _readSeq;

    private LogFileDto? _selectedFile;
    private string _level = "all";
    private string _contains = "";
    private int _tailCount = 500;
    private bool _wrap;
    private bool _live;
    private bool _loading;
    private string _errorMessage = "";
    private string _tailStatus = "idle";
    private int _totalLines;
    private int _filteredTotal;
    private int _returned;
    private string _historyFile = "";
    private bool _atBottom = true;
    private int _newLinesCount;

    public LogsViewModel(
        ElingApiClient apiClient,
        InstanceAddress address,
        ILogger<LogsViewModel> logger,
        ILoggerFactory loggerFactory,
        Func<string, LogTailStream>? tailFactory = null,
        Func<Action, bool>? uiDispatcher = null)
    {
        _apiClient = apiClient;
        _logger = logger;
        _tailFactory = tailFactory
            ?? (path => new LogTailStream(
                address.Current,
                path,
                loggerFactory.CreateLogger<LogTailStream>(),
                apiClient.HttpClientFactory));
        // Stream events arrive on the SSE thread; collection updates must land
        // on the UI thread in production. Tests have no message loop, so they
        // inject an inline dispatcher.
        _uiDispatcher = uiDispatcher ?? (action =>
        {
            if (Dispatcher.UIThread.CheckAccess())
            {
                action();
                return true;
            }

            Dispatcher.UIThread.Post(action);
            return false;
        });

        LoadCommand = ReactiveCommand.CreateFromTask(LoadAsync);
        RefreshCommand = ReactiveCommand.CreateFromTask(RefreshAsync);
        ApplyFiltersCommand = ReactiveCommand.CreateFromTask(ApplyFiltersAsync);
        ToggleLiveCommand = ReactiveCommand.Create(ToggleLive);
        ScrollToBottomCommand = ReactiveCommand.Create(() => ScrollToBottom());
    }

    /// <summary>Raised when the viewer should move to the newest line.</summary>
    public event Action? ScrollToEndRequested;

    public ObservableCollection<LogFileDto> Files { get; } = [];

    public ObservableCollection<LogLineRow> LogLines { get; } = [];

    public IReadOnlyList<string> Levels { get; } = ["all", "DEBUG", "INFO", "WARN", "ERROR", "FATAL"];

    public IReadOnlyList<int> TailOptions { get; } = [100, 500, 1000, 5000];

    public ReactiveCommand<System.Reactive.Unit, System.Reactive.Unit> LoadCommand { get; }
    public ReactiveCommand<System.Reactive.Unit, System.Reactive.Unit> RefreshCommand { get; }
    public ReactiveCommand<System.Reactive.Unit, System.Reactive.Unit> ApplyFiltersCommand { get; }
    public ReactiveCommand<System.Reactive.Unit, System.Reactive.Unit> ToggleLiveCommand { get; }
    public ReactiveCommand<System.Reactive.Unit, System.Reactive.Unit> ScrollToBottomCommand { get; }

    public LogFileDto? SelectedFile
    {
        get => _selectedFile;
        set
        {
            if (_selectedFile == value) return;
            this.RaiseAndSetIfChanged(ref _selectedFile, value);
            this.RaisePropertyChanged(nameof(SelectedFileLabel));
        }
    }

    public string SelectedFileLabel => SelectedFile is null
        ? "Active log"
        : SelectedFile.IsActive
            ? $"{SelectedFile.Name} (active)"
            : SelectedFile.Name;

    public string Level
    {
        get => _level;
        set => this.RaiseAndSetIfChanged(ref _level, value);
    }

    public string Contains
    {
        get => _contains;
        set => this.RaiseAndSetIfChanged(ref _contains, value);
    }

    public int TailCount
    {
        get => _tailCount;
        set => this.RaiseAndSetIfChanged(ref _tailCount, value);
    }

    public bool Wrap
    {
        get => _wrap;
        set
        {
            if (_wrap == value) return;
            this.RaiseAndSetIfChanged(ref _wrap, value);
            this.RaisePropertyChanged(nameof(LogTextWrapping));
        }
    }

    public TextWrapping LogTextWrapping => Wrap ? TextWrapping.Wrap : TextWrapping.NoWrap;

    public bool Live
    {
        get => _live;
        private set
        {
            if (_live == value) return;
            this.RaiseAndSetIfChanged(ref _live, value);
            this.RaisePropertyChanged(nameof(LiveButtonText));
            this.RaisePropertyChanged(nameof(LiveBadgeText));
            this.RaisePropertyChanged(nameof(LiveBadgeColor));
            this.RaisePropertyChanged(nameof(FooterText));
        }
    }

    public string LiveButtonText => Live ? "Stop" : "Live";

    public string TailStatus
    {
        get => _tailStatus;
        private set
        {
            if (_tailStatus == value) return;
            this.RaiseAndSetIfChanged(ref _tailStatus, value);
            this.RaisePropertyChanged(nameof(LiveBadgeText));
            this.RaisePropertyChanged(nameof(LiveBadgeColor));
        }
    }

    public string LiveBadgeText => Live
        ? TailStatus == "connected" ? "● Live" : $"○ {TailStatus}"
        : "History";

    public string LiveBadgeColor => Live && TailStatus == "connected" ? "#10b981" : "#6b7280";

    public bool Loading
    {
        get => _loading;
        private set
        {
            if (_loading == value) return;
            this.RaiseAndSetIfChanged(ref _loading, value);
            this.RaisePropertyChanged(nameof(ShowEmpty));
        }
    }

    public string ErrorMessage
    {
        get => _errorMessage;
        private set
        {
            if (_errorMessage == value) return;
            this.RaiseAndSetIfChanged(ref _errorMessage, value);
            this.RaisePropertyChanged(nameof(HasError));
        }
    }

    public bool HasError => !string.IsNullOrEmpty(ErrorMessage);

    public bool ShowEmpty => LogLines.Count == 0 && !Loading;

    public string EmptyText => "No matching log lines.";

    public string FooterText
    {
        get
        {
            if (Live)
            {
                return _historyFile.Length == 0
                    ? $"Live · {LogLines.Count} lines"
                    : $"Live · {LogLines.Count} lines (of {_totalLines})";
            }

            return _historyFile.Length == 0
                ? "—"
                : $"Showing {_returned} of {_filteredTotal} lines · {_historyFile}";
        }
    }

    public string FilesFooter => $"{Files.Count} files";

    public bool AtBottom
    {
        get => _atBottom;
        set
        {
            if (_atBottom == value) return;
            this.RaiseAndSetIfChanged(ref _atBottom, value);
            if (value) NewLinesCount = 0;
        }
    }

    public int NewLinesCount
    {
        get => _newLinesCount;
        private set
        {
            if (_newLinesCount == value) return;
            this.RaiseAndSetIfChanged(ref _newLinesCount, value);
            this.RaisePropertyChanged(nameof(HasNewLines));
            this.RaisePropertyChanged(nameof(NewLinesText));
        }
    }

    public bool HasNewLines => NewLinesCount > 0;

    public string NewLinesText => $"↓ {NewLinesCount} new lines";

    /// <summary>Loads the file list and the current read; the page calls it on show.</summary>
    public async Task LoadAsync()
    {
        await LoadFilesAsync();
        await LoadHistoryAsync();
    }

    /// <summary>History reload; the live tail owns the view while it runs.</summary>
    public async Task RefreshAsync()
    {
        if (Live) return;
        await LoadFilesAsync();
        await LoadHistoryAsync();
    }

    /// <summary>
    /// A level/contains/tail/date change: restart the tail when live, re-read
    /// the history otherwise.
    /// </summary>
    public async Task ApplyFiltersAsync()
    {
        if (Live)
        {
            ResetToHistory();
            StartTail();
            return;
        }

        await LoadHistoryAsync();
    }

    public void ToggleLive()
    {
        if (Live)
        {
            StopLive();
            return;
        }

        Live = true;
        NewLinesCount = 0;
        StartTail();
    }

    private async Task LoadFilesAsync()
    {
        var files = await _apiClient.GetLogFilesAsync(DefaultStream);
        if (files is null)
        {
            _logger.LogWarning("Could not list the {Stream} log files", DefaultStream);
            ErrorMessage = "Failed to list log files.";
            return;
        }

        var previous = SelectedFile?.Name;
        Files.Clear();
        foreach (var file in files)
        {
            Files.Add(file);
        }

        SelectedFile = Files.FirstOrDefault(file => file.Name == previous)
            ?? Files.FirstOrDefault(file => file.IsActive)
            ?? Files.FirstOrDefault();
        this.RaisePropertyChanged(nameof(FilesFooter));
    }

    private async Task LoadHistoryAsync()
    {
        var seq = ++_readSeq;
        Loading = true;
        ErrorMessage = "";
        try
        {
            var read = await _apiClient.ReadLogAsync(
                DefaultStream,
                SelectedFile?.DateKey,
                Level,
                Contains,
                TailCount);

            // A newer read (another filter change) owns the view; this answer is stale.
            if (seq != _readSeq) return;
            if (read is null)
            {
                _logger.LogWarning("Could not read the {Stream} logs (file {File})", DefaultStream, SelectedFile?.Name);
                ErrorMessage = "Failed to read logs.";
                return;
            }

            _historyLines = read.Lines ?? [];
            _historyBase = new HashSet<string>(_historyLines, StringComparer.Ordinal);
            _totalLines = read.TotalLines;
            _filteredTotal = read.FilteredTotal;
            _returned = read.Returned;
            _historyFile = read.File ?? "";

            LogLines.Clear();
            foreach (var line in _historyLines)
            {
                LogLines.Add(LogLineRow.From(line));
            }

            RaiseViewerState();
        }
        finally
        {
            if (seq == _readSeq) Loading = false;
        }
    }

    private void StartTail()
    {
        StopTail();
        var tail = _tailFactory(BuildTailPath());
        tail.LineReceived += OnTailLine;
        tail.StatusChanged += OnTailStatus;
        _tail = tail;
        TailStatus = "connecting";
        tail.Start();
    }

    /// <summary>
    /// The tail URL, mirroring the dashboard hook: the stream parameter is
    /// omitted (the backend defaults to backend), and "all" is not sent.
    /// </summary>
    public string BuildTailPath()
    {
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(Level) && !string.Equals(Level, "all", StringComparison.OrdinalIgnoreCase))
        {
            parts.Add($"level={Uri.EscapeDataString(Level)}");
        }

        if (!string.IsNullOrWhiteSpace(Contains))
        {
            parts.Add($"contains={Uri.EscapeDataString(Contains)}");
        }

        parts.Add($"tail={TailCount}");
        return $"api/logs/tail?{string.Join("&", parts)}";
    }

    private void OnTailLine(string line)
    {
        _uiDispatcher(() =>
        {
            // The backend already filters; this is the dashboard's client-side
            // safety net, kept so both viewers agree on what a level means.
            if (!LogLineRow.MatchesLevel(line, Level)) return;
            if (!LogLineRow.MatchesContains(line, Contains)) return;
            if (_historyBase.Contains(line)) return;

            LogLines.Add(LogLineRow.From(line));
            while (LogLines.Count > MaxBuffer)
            {
                LogLines.RemoveAt(0);
            }

            if (AtBottom)
            {
                ScrollToEndRequested?.Invoke();
            }
            else
            {
                NewLinesCount++;
            }

            this.RaisePropertyChanged(nameof(FooterText));
            this.RaisePropertyChanged(nameof(ShowEmpty));
        });
    }

    private void OnTailStatus(string status)
    {
        _uiDispatcher(() => TailStatus = status);
    }

    /// <summary>Stops the live tail; the page calls it when it is left.</summary>
    public void StopLive()
    {
        StopTail();
        Live = false;
        TailStatus = "idle";
    }

    private void StopTail()
    {
        var tail = _tail;
        if (tail is null) return;
        _tail = null;
        tail.LineReceived -= OnTailLine;
        tail.StatusChanged -= OnTailStatus;
        tail.Stop();
        tail.Dispose();
    }

    /// <summary>Puts the viewer back on the last history read.</summary>
    private void ResetToHistory()
    {
        LogLines.Clear();
        foreach (var line in _historyLines)
        {
            LogLines.Add(LogLineRow.From(line));
        }

        NewLinesCount = 0;
        RaiseViewerState();
    }

    private void ScrollToBottom()
    {
        AtBottom = true;
        NewLinesCount = 0;
        ScrollToEndRequested?.Invoke();
    }

    private void RaiseViewerState()
    {
        this.RaisePropertyChanged(nameof(FooterText));
        this.RaisePropertyChanged(nameof(ShowEmpty));
    }

    public void Dispose()
    {
        StopTail();
        GC.SuppressFinalize(this);
    }
}
