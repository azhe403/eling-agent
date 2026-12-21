using Eling.Backend.Approval;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Eling.Backend.Apiker;

/// <summary>
/// Turns changes to the Apiker approval queue into signal-only frames on the
/// shared <c>/api/db-approvals/stream</c>. Nobody polls the queue any more, so
/// this also looks on every tick while a request is pending: that is what
/// expires a request whose agent died.
/// </summary>
public sealed class ApikerApprovalChangeWatcher : IDisposable
{
    private static readonly TimeSpan DefaultInterval = TimeSpan.FromSeconds(1);

    private readonly object _sync = new();
    private readonly ApikerApprovalStore _apikerStore;
    private readonly ToolApprovalBroadcaster _toolBroadcaster;
    private readonly TimeSpan _interval;
    private readonly ILogger<ApikerApprovalChangeWatcher> _logger;

    private string? _lastToken;
    private string? _lastSignature;
    private bool _pending;
    private CancellationTokenSource? _cts;
    private bool _started;
    private bool _disposed;

    public ApikerApprovalChangeWatcher(
        ApikerApprovalStore store,
        ToolApprovalBroadcaster broadcaster,
        TimeSpan? interval = null,
        ILogger<ApikerApprovalChangeWatcher>? logger = null)
    {
        _apikerStore = store ?? throw new ArgumentNullException(nameof(store));
        _toolBroadcaster = broadcaster ?? throw new ArgumentNullException(nameof(broadcaster));
        if (interval is { } value && value <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(interval), "The check interval must be positive.");
        }

        _interval = interval ?? DefaultInterval;
        _logger = logger ?? NullLogger<ApikerApprovalChangeWatcher>.Instance;
    }

    /// <summary>Starts the check loop. Idempotent; a disposed watcher cannot restart.</summary>
    public void Start()
    {
        lock (_sync)
        {
            if (_disposed || _started) return;

            // The state at start is the baseline: only later changes are worth a frame.
            try
            {
                _lastToken = _apikerStore.ChangeToken();
                _lastSignature = _apikerStore.Signature();
                _pending = _apikerStore.Pending().Count > 0;
            }
            catch (Exception ex)
            {
                // Unknown state: the first tick looks again instead of trusting a baseline.
                _logger.LogWarning(ex, "Could not read the Apiker approval baseline; the first tick will retry it.");
                _lastToken = null;
                _lastSignature = null;
                _pending = true;
            }

            var cts = new CancellationTokenSource();
            _cts = cts;
            _ = Task.Run(() => RunAsync(cts.Token));
            _started = true;
            _logger.LogInformation("Watching the Apiker approval queue for changes every {Interval}.", _interval);
        }
    }

    /// <summary>
    /// One look at the queue. Reads the file only when its token moved or a
    /// request was pending at the last look; publishes when the visible
    /// signature changed. Returns true when it published.
    /// </summary>
    internal bool CheckOnce()
    {
        lock (_sync)
        {
            // The token is read first, so a write landing mid-check is seen next tick.
            var token = _apikerStore.ChangeToken();
            if (token == _lastToken && !_pending) return false;

            var signature = _apikerStore.Signature();
            var pending = _apikerStore.Pending().Count > 0;
            var changed = signature != _lastSignature;
            _lastToken = token;
            _lastSignature = signature;
            _pending = pending;

            if (!changed) return false;
            _toolBroadcaster.Publish();
            return true;
        }
    }

    private async Task RunAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(_interval);
        try
        {
            while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
            {
                try
                {
                    CheckOnce();
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Apiker approval change check failed; it will retry on the next tick.");
                }
            }
        }
        catch (OperationCanceledException)
        {
            _logger.LogDebug("Apiker approval change check stopped (cancelled).");
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Apiker approval change check loop stopped unexpectedly.");
        }
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed) return;
            _disposed = true;
            try { _cts?.Cancel(); }
            catch (Exception ex) { _logger.LogWarning(ex, "Failed to cancel the Apiker approval check loop."); }
            _cts = null;
        }
    }
}
