using Eling.Backend.Services;
using Eling.Core.Logging;
using Eling.Core.Scope;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Eling.Backend;

/// <summary>
/// Watches the machine-global <c>commit-leases.json</c> and turns on-disk
/// changes — writes from any process, including a peer whose HTTP notifier
/// posts to a different dashboard port — into <c>commit-lease</c> SSE broadcasts.
///
/// The store writes atomically (temp file + move), so the watcher arms on the
/// DIRECTORY with a filename filter rather than on the file itself: a watched
/// file handle would follow the inode that gets replaced and miss the move.
/// A dirty flag per event (O(1), no I/O) and a fixed-interval drain keep bursts
/// coalesced; the flag is cleared BEFORE broadcasting so a write landing
/// mid-drain re-arms it for the next tick. Nothing is lost.
///
/// Owner-only: peers own no SSE subscribers, so watching there would burn
/// handles for nobody. The mutation-side HTTP relay stays in place for the
/// same-process fast path; a frame from both paths is harmless because every
/// frame is a full snapshot, not a delta.
/// </summary>
public sealed class CommitLeaseFileWatcher : IDisposable
{
    public const string Topic = HttpCoordinatorCommitLeaseChangeNotifier.LeaseTopic;
    public const string StoreFileName = "commit-leases.json";

    private static readonly TimeSpan DefaultInterval = TimeSpan.FromSeconds(1);

    private readonly object _sync = new();
    private readonly MemoryChangeBroadcaster _memoryBroadcaster;
    private readonly string _directory;
    private readonly TimeSpan _interval;
    private readonly ILogger<CommitLeaseFileWatcher> _logger;
    private readonly RepeatLogLimiter _repeatLogLimit;

    private int _dirty;
    private FileSystemWatcher? _watcher;
    private CancellationTokenSource? _cts;
    private bool _started;
    private bool _disposed;

    public CommitLeaseFileWatcher(
        MemoryChangeBroadcaster broadcaster,
        string? directory = null,
        TimeSpan? interval = null,
        ILogger<CommitLeaseFileWatcher>? logger = null,
        TimeProvider? time = null)
    {
        _memoryBroadcaster = broadcaster ?? throw new ArgumentNullException(nameof(broadcaster));
        if (interval is { } value && value <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(interval), "The drain interval must be positive.");
        _directory = directory ?? CentralAgentDirectory.Resolve();
        _interval = interval ?? DefaultInterval;
        _logger = logger ?? NullLogger<CommitLeaseFileWatcher>.Instance;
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
                _logger.LogError(ex, "Could not arm the commit-lease file watcher on {Directory}; realtime lease updates are unavailable.", _directory);
                _watcher?.Dispose();
                _watcher = null;
                return;
            }

            var cts = new CancellationTokenSource();
            _cts = cts;
            _ = Task.Run(() => DrainAsync(cts));
            _started = true;
            _logger.LogInformation("Watching the commit-lease store for changes: {Directory}", _directory);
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
        if (_repeatLogLimit.ShouldWarn("commit-lease"))
        {
            _logger.LogWarning(exception, "Commit-lease file watcher error; flagging the store dirty for the next drain.");
        }
        else
        {
            _logger.LogDebug(exception, "Commit-lease file watcher error (repeat suppressed); the store stays dirty for the next drain.");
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
                    await _memoryBroadcaster.NotifyAsync(Topic).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    Interlocked.Exchange(ref _dirty, 1);
                    _logger.LogWarning(ex, "Commit-lease broadcast failed; it will retry on the next tick.");
                }
            }
        }
        catch (OperationCanceledException)
        {
            _logger.LogDebug("Commit-lease file watcher drain stopped (cancelled).");
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Commit-lease file watcher drain stopped unexpectedly.");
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
                _logger.LogWarning(ex, "Failed to dispose the commit-lease file watcher cleanly.");
            }
            try { _cts?.Cancel(); }
            catch (Exception ex) { _logger.LogWarning(ex, "Failed to cancel the commit-lease drain loop."); }
            try { _cts?.Dispose(); }
            catch (Exception ex) { _logger.LogWarning(ex, "Failed to dispose the commit-lease drain loop."); }
            _cts = null;
        }
    }
}
