using Eling.Core.Notifications;
using Microsoft.Extensions.Logging;

namespace Eling.Backend.Notifications;

/// <summary>
/// The attention trigger for browser push. It consumes the same full-snapshot
/// channel the SSE clients use and pushes only entries that are unread and new
/// - or unread again after a dedupe upsert cleared their read time. The first
/// frame only seeds the known set, so restarting the backend never re-pushes
/// the backlog. Running in the dashboard owner and reading the shared store
/// means a producer in any process (MCP host, scheduler) is covered without
/// carrying push code itself.
/// </summary>
public sealed class WebPushDispatcher : IDisposable
{
    private readonly NotificationBroadcaster _notificationBroadcaster;
    private readonly IWebPushSender _webSender;
    private readonly ILogger<WebPushDispatcher> _logger;
    private readonly CancellationTokenSource _cts = new();
    private readonly Dictionary<string, DateTimeOffset?> _known = new(StringComparer.Ordinal);
    private Task? _loop;

    public WebPushDispatcher(
        NotificationBroadcaster broadcaster,
        IWebPushSender sender,
        ILogger<WebPushDispatcher> logger)
    {
        _notificationBroadcaster = broadcaster ?? throw new ArgumentNullException(nameof(broadcaster));
        _webSender = sender ?? throw new ArgumentNullException(nameof(sender));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>Starts consuming the feed once; later calls are no-ops.</summary>
    public void Start()
    {
        _loop ??= RunAsync(_cts.Token);
    }

    private async Task RunAsync(CancellationToken ct)
    {
        try
        {
            var first = true;
            await foreach (var snapshot in _notificationBroadcaster.SubscribeAsync(ct).ConfigureAwait(false))
            {
                if (first)
                {
                    first = false;
                    Seed(_known, snapshot.Notifications);
                    continue;
                }

                foreach (var entry in SelectNewAttention(_known, snapshot.Notifications))
                {
                    try
                    {
                        var result = await _webSender.SendAsync(ToPayload(entry), ct).ConfigureAwait(false);
                        _logger.LogDebug(
                            "Pushed {Id}: sent {Sent}, failed {Failed}, removed {Removed}.",
                            entry.Id,
                            result.Sent,
                            result.Failed,
                            result.Removed);
                    }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        _logger.LogWarning(ex, "Dispatching a browser push for {Id} failed.", entry.Id);
                    }
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            _logger.LogDebug("Web push dispatcher stopped (shutdown).");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Web push dispatcher stopped unexpectedly.");
        }
    }

    /// <summary>Records the current feed as already known; nothing is pushed for it.</summary>
    internal static void Seed(IDictionary<string, DateTimeOffset?> known, IReadOnlyList<ElingNotification> current)
    {
        ArgumentNullException.ThrowIfNull(known);
        ArgumentNullException.ThrowIfNull(current);
        foreach (var entry in current)
        {
            known[entry.Id] = entry.ReadAt;
        }
    }

    /// <summary>
    /// Pure decision for one frame: unread entries that are new or became unread
    /// again, while the map is advanced and ids no longer in the feed are
    /// forgotten (so a cleared-then-recreated entry can push again).
    /// </summary>
    internal static IReadOnlyList<ElingNotification> SelectNewAttention(
        IDictionary<string, DateTimeOffset?> known,
        IReadOnlyList<ElingNotification> current)
    {
        ArgumentNullException.ThrowIfNull(known);
        ArgumentNullException.ThrowIfNull(current);

        var selected = new List<ElingNotification>();
        var present = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in current)
        {
            present.Add(entry.Id);
            var isNew = !known.TryGetValue(entry.Id, out var previous);
            var becameUnread = !isNew && previous is not null && entry.ReadAt is null;
            if (entry.ReadAt is null && (isNew || becameUnread))
            {
                selected.Add(entry);
            }

            known[entry.Id] = entry.ReadAt;
        }

        foreach (var id in known.Keys.Where(id => !present.Contains(id)).ToList())
        {
            known.Remove(id);
        }

        return selected;
    }

    private static WebPushPayload ToPayload(ElingNotification entry) => new(
        entry.Id,
        entry.Title,
        entry.Message,
        entry.Link,
        entry.Level,
        entry.Source);

    public void Dispose()
    {
        _cts.Cancel();
        _cts.Dispose();
    }
}
