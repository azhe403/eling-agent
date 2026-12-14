using Eling.Core.Logging;
using Eling.Core.Scope;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Eling.Backend.Notifications;

/// <summary>
/// Watches the machine-global <c>notifications.json</c> and turns on-disk
/// changes - writes from any process, including an MCP host or the scheduler
/// whose mutation never reaches this process - into SSE snapshot broadcasts.
///
/// The store writes atomically (temp file + move), so the watcher arms on the
/// DIRECTORY with a filename filter rather than on the file itself: a watched
/// file handle would follow the inode that gets replaced and miss the move.
/// A dirty flag per event (O(1), no I/O) and a fixed-interval drain keep bursts
/// coalesced; the flag is cleared BEFORE broadcasting so a write landing
/// mid-drain re-arms it for the next tick. Nothing is lost.
///
/// Owner-only: peers own no SSE subscribers, so watching there would burn
/// handles for nobody. Duplicate frames are harmless - every frame is a full
/// snapshot.
/// </summary>
public sealed class NotificationFileWatcher : IDisposable
{
    public const string StoreFileName = "notifications.json";

    private static readonly TimeSpan DefaultInterval = TimeSpan.FromSeconds(1);

    private readonly object _sync = new();
    private readonly NotificationBroadcaster _notificationBroadcaster;
    private readonly string _directory;
    private readonly TimeSpan _interval;
    private readonly ILogger<NotificationFileWatcher> _logger;
    private readonly RepeatLogLimiter _repeatLogLimit;

    private int _dirty;
    private FileSystemWatcher? _watcher;
    private CancellationTokenSource? _cts;
    private bool _started;
    private bool _disposed;

    public NotificationFileWatcher(
        NotificationBroadcaster broadcaster,
        string? directory = null,
        TimeSpan? interval = null,
        ILogger<NotificationFileWatcher>? logger = null,
        TimeProvider? time = null)
    {
        _notificationBroadcaster = broadcaster ?? throw new ArgumentNullException(nameof(broadcaster));
        if (interval is { } value && value <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(interval), "The drain interval must be positive.");
        }

        _directory = directory ?? CentralAgentDirectory.Resolve();
        _interval = interval ?? DefaultInterval;
        _logger = logger ?? NullLogger<NotificationFileWatcher>.Instance;
        _repeatLogLimit = new RepeatLogLimiter(time);
    }

    /// <summary>Starts watching. Idempotent; a disposed watcher cannot restart.</summary>
    public void Start()
    {
        lock (_sync)
        {
            if (_disposed || _started) return;
            try
            {
                Directory.CreateDirectory(_directory);
                _watcher = new FileSystemWatcher(_directory, StoreFileName)
                {
                    NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName,
                };
                _watcher.Created += OnFileEvent;
                _watcher.Changed += OnFileEvent;
                _watcher.Renamed += OnFileEvent;
                _watcher.Error += OnWatcherError;
                _watcher.EnableRaisingEvents = true;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Could not arm the notification file watcher on {Directory}; realtime feed updates are unavailable.", _directory);
                _watcher?.Dispose();
                _watcher = null;
                return;
            }

            var cts = new CancellationTokenSource();
            _cts = cts;
            _ = Task.Run(() => DrainAsync(cts));
            _started = true;
            _logger.LogInformation("Watching the notification store for changes: {Directory}", _directory);
        }
    }

    private void OnFileEvent(object sender, FileSystemEventArgs e) =>
        Interlocked.Exchange(ref _dirty, 1);

    private void OnWatcherError(object sender, ErrorEventArgs e) => HandleWatcherError(e.GetException());

    /// <summary>
    /// An overflow can drop events, so the store is flagged dirty for the next
    /// drain whatever happens. The warning is rate-limited: one record per
    /// window says the same thing as hundreds.
    /// </summary>
    internal void HandleWatcherError(Exception exception)
    {
        Interlocked.Exchange(ref _dirty, 1);
        if (_repeatLogLimit.ShouldWarn("notifications"))
        {
            _logger.LogWarning(exception, "Notification file watcher error; flagging the store dirty for the next drain.");
        }
        else
        {
            _logger.LogDebug(exception, "Notification file watcher error (repeat suppressed); the store stays dirty for the next drain.");
        }
    }

    /// <summary>Whether a broadcast is pending. Exposed for the error-path test.</summary>
    internal bool IsDirtyPending => Volatile.Read(ref _dirty) != 0;

    private async Task DrainAsync(CancellationTokenSource cts)
    {
        using var timer = new PeriodicTimer(_interval);
        try
        {
            while (await timer.WaitForNextTickAsync(cts.Token).ConfigureAwait(false))
            {
                if (Interlocked.Exchange(ref _dirty, 0) == 0) continue;
                try
                {
                    await _notificationBroadcaster.NotifyAsync(cts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (cts.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    Interlocked.Exchange(ref _dirty, 1);
                    _logger.LogWarning(ex, "Notification broadcast failed; it will retry on the next tick.");
                }
            }
        }
        catch (OperationCanceledException)
        {
            _logger.LogDebug("Notification file watcher drain stopped (cancelled).");
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Notification file watcher drain stopped unexpectedly.");
        }
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed) return;
            _disposed = true;
            try
            {
                if (_watcher is not null)
                {
                    _watcher.EnableRaisingEvents = false;
                    _watcher.Created -= OnFileEvent;
                    _watcher.Changed -= OnFileEvent;
                    _watcher.Renamed -= OnFileEvent;
                    _watcher.Error -= OnWatcherError;
                    _watcher.Dispose();
                    _watcher = null;
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to dispose the notification file watcher cleanly.");
            }

            try { _cts?.Cancel(); }
            catch (Exception ex) { _logger.LogWarning(ex, "Failed to cancel the notification drain loop."); }
            try { _cts?.Dispose(); }
            catch (Exception ex) { _logger.LogWarning(ex, "Failed to dispose the notification drain loop."); }
            _cts = null;
        }
    }
}
