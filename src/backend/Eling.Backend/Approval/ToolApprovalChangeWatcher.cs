using System.Text.Json;
using Eling.Core.Logging;
using Eling.Core.Scope;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Eling.Backend.Approval;

/// <summary>
/// Watches the machine-global <c>db-approvals.json</c> and turns meaningful
/// on-disk changes - writes from any process, including an MCP host whose
/// mutation never reaches this one - into signal-only SSE nudges.
///
/// <para>
/// A waiting request is heartbeated every 400 ms, and each heartbeat rewrites
/// the whole file: watching mtime would push 2.5 frames a second for nothing.
/// The watcher therefore compares <see cref="ToolApprovalSignature"/> - what a
/// person would see - so a heartbeat-only rewrite is ignored, while a filed,
/// decided or expired request, a grant or a settings change still notifies.
/// </para>
/// <para>
/// The store writes atomically (temp file plus move), so the watcher arms on
/// the DIRECTORY with a filename filter rather than on the file itself: a
/// watched file handle follows the inode that gets replaced and misses the
/// move. A dirty flag per event and a fixed-interval drain coalesce bursts; the
/// flag is cleared BEFORE checking, so a write landing mid-drain re-arms it.
/// </para>
/// Owner-only: peers have no SSE subscribers, so watching there would burn
/// handles for nobody.
/// </summary>
public sealed class ToolApprovalChangeWatcher : IDisposable
{
    public const string StoreFileName = "db-approvals.json";

    private static readonly TimeSpan DefaultInterval = TimeSpan.FromSeconds(1);

    private readonly object _sync = new();
    private readonly ToolApprovalBroadcaster _toolBroadcaster;
    private readonly string _directory;
    private readonly TimeSpan _interval;
    private readonly ILogger<ToolApprovalChangeWatcher> _logger;
    private readonly RepeatLogLimiter _repeatLogLimit;

    private string? _lastSignature;
    private int _dirty;
    private FileSystemWatcher? _watcher;
    private CancellationTokenSource? _cts;
    private bool _started;
    private bool _disposed;

    public ToolApprovalChangeWatcher(
        ToolApprovalBroadcaster broadcaster,
        string? directory = null,
        TimeSpan? interval = null,
        ILogger<ToolApprovalChangeWatcher>? logger = null,
        TimeProvider? time = null)
    {
        _toolBroadcaster = broadcaster ?? throw new ArgumentNullException(nameof(broadcaster));
        if (interval is { } value && value <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(interval), "The drain interval must be positive.");
        }

        _directory = directory ?? CentralAgentDirectory.Resolve();
        _interval = interval ?? DefaultInterval;
        _logger = logger ?? NullLogger<ToolApprovalChangeWatcher>.Instance;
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
                _logger.LogError(ex, "Could not arm the approval file watcher on {Directory}; realtime approval updates are unavailable.", _directory);
                _watcher?.Dispose();
                _watcher = null;
                return;
            }

            // The current state is what a new subscriber loads over REST; only
            // changes after this point are worth a frame.
            _lastSignature = CurrentSignature();
            if (_lastSignature is null) Interlocked.Exchange(ref _dirty, 1);

            var cts = new CancellationTokenSource();
            _cts = cts;
            _ = Task.Run(() => DrainAsync(cts));
            _started = true;
            _logger.LogInformation("Watching the approval store for changes: {Directory}", _directory);
        }
    }

    private void OnFileEvent(object sender, FileSystemEventArgs e) =>
        Interlocked.Exchange(ref _dirty, 1);

    private void OnWatcherError(object sender, ErrorEventArgs e) => HandleWatcherError(e.GetException());

    /// <summary>
    /// An overflow can drop events, so the store is flagged dirty for the next
    /// drain whatever happens. The warning is rate-limited.
    /// </summary>
    internal void HandleWatcherError(Exception exception)
    {
        Interlocked.Exchange(ref _dirty, 1);
        if (_repeatLogLimit.ShouldWarn("approvals"))
        {
            _logger.LogWarning(exception, "Approval file watcher error; flagging the store dirty for the next drain.");
        }
        else
        {
            _logger.LogDebug(exception, "Approval file watcher error (repeat suppressed); the store stays dirty for the next drain.");
        }
    }

    /// <summary>Whether a check is pending. Exposed for the error-path test.</summary>
    internal bool IsDirtyPending => Volatile.Read(ref _dirty) != 0;

    /// <summary>
    /// Reads the file and says whether it means something new since the last
    /// look. A heartbeat-only rewrite reads as unchanged; a failed read does too,
    /// but leaves the store dirty so the next tick looks again. Exposed for the
    /// tests that pin both rules.
    /// </summary>
    internal bool HasMeaningfullyChanged()
    {
        var signature = CurrentSignature();
        if (signature is null)
        {
            Interlocked.Exchange(ref _dirty, 1);
            return false;
        }

        if (string.Equals(signature, _lastSignature, StringComparison.Ordinal)) return false;
        _lastSignature = signature;
        return true;
    }

    /// <summary>What the file says now, or null when it could not be read.</summary>
    private string? CurrentSignature()
    {
        var path = Path.Combine(_directory, StoreFileName);
        string json;
        try
        {
            json = File.Exists(path) ? File.ReadAllText(path) : "";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogDebug(ex, "Could not read the approval store; it will be read again.");
            return null;
        }

        try
        {
            return ToolApprovalSignature.OfJson(json);
        }
        catch (JsonException)
        {
            // A hand-edited, broken file is still worth one frame: the page's
            // REST load is what reports the problem. Same content, same frame.
            return "unreadable:" + json.GetHashCode(StringComparison.Ordinal);
        }
    }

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
                    if (HasMeaningfullyChanged())
                    {
                        _toolBroadcaster.Publish();
                    }
                }
                catch (Exception ex)
                {
                    Interlocked.Exchange(ref _dirty, 1);
                    _logger.LogWarning(ex, "Approval change check failed; it will retry on the next tick.");
                }
            }
        }
        catch (OperationCanceledException)
        {
            _logger.LogDebug("Approval file watcher drain stopped (cancelled).");
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Approval file watcher drain stopped unexpectedly.");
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
                _logger.LogWarning(ex, "Failed to dispose the approval file watcher cleanly.");
            }

            try { _cts?.Cancel(); }
            catch (Exception ex) { _logger.LogWarning(ex, "Failed to cancel the approval drain loop."); }
            try { _cts?.Dispose(); }
            catch (Exception ex) { _logger.LogWarning(ex, "Failed to dispose the approval drain loop."); }
            _cts = null;
        }
    }
}
