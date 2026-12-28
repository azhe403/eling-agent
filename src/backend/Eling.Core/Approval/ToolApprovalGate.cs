using Eling.Core.Database;
using Eling.Core.Notifications;
using Microsoft.Extensions.Logging;

namespace Eling.Core.Approval;

/// <summary>
/// The waiting half of the approval queue: files one tool call as a request,
/// keeps it alive while it waits, and turns the queue's state into an answer -
/// a standing grant skips the wait, a person's approval or denial ends it, and
/// the wait limit (or the caller going away) expires it.
///
/// <para>
/// The wait limit is read from the store at the start of every call, so a
/// change in the dashboard applies to the next one. The poll interval is the
/// constructor's, 400 ms unless a caller picks another.
/// </para>
/// </summary>
public sealed class ToolApprovalGate : IToolApprovalGate
{
    /// <summary>How often a waiting call refreshes its heartbeat and re-reads the decision.</summary>
    private static readonly TimeSpan DefaultPoll = TimeSpan.FromMilliseconds(400);

    private readonly IToolApprovalStore _toolApprovalStore;
    private readonly TimeProvider _time;
    private readonly TimeSpan _poll;
    private readonly INotificationPublisher? _notificationPublisher;
    private readonly ILogger<ToolApprovalGate>? _logger;

    public ToolApprovalGate(
        IToolApprovalStore store,
        TimeProvider time,
        TimeSpan? poll = null,
        INotificationPublisher? notifications = null,
        ILogger<ToolApprovalGate>? logger = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(time);
        _toolApprovalStore = store;
        _time = time;
        _poll = poll ?? DefaultPoll;
        _notificationPublisher = notifications;
        _logger = logger;
    }

    public async Task<ToolApprovalOutcome> RequestAsync(ToolApprovalRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);

        // Read per call: a wait limit chosen in the dashboard applies to the next call.
        var wait = TimeSpan.FromSeconds(_toolApprovalStore.Settings().WaitSeconds);
        var now = _time.GetUtcNow();

        // A standing grant answers without filing anything - except on a
        // Production connection. A grant is not revoked when the connection's
        // environment changes, so one made while it was Development would
        // otherwise auto-allow a production mutation; Production always asks
        // a person.
        if (request.AllowAuto && request.Environment != DatabaseEnvironment.Production)
        {
            var grants = _toolApprovalStore.GrantsFor(request.ConnectionId);
            if (grants.Any(grant => grant.Covers(request.Operation, now)))
            {
                return new ToolApprovalOutcome(true, Auto: true);
            }
        }

        // The gate owns the clock and the initial state: a caller that forgot
        // the stamps (or filed a decided status) would otherwise leave a
        // request Decide expires at once as stale.
        var filed = request with
        {
            Status = ToolApprovalStatus.Pending,
            CreatedAt = now,
            HeartbeatAt = now,
        };

        _toolApprovalStore.Create(filed);
        await PublishPendingAsync(filed, ct);
        var deadline = _time.GetUtcNow() + wait;

        try
        {
            while (true)
            {
                ct.ThrowIfCancellationRequested();

                // Heartbeat before reading, so the request is fresh for whoever decides it.
                _toolApprovalStore.Heartbeat(request.Id);
                var current = _toolApprovalStore.Find(request.Id);

                if (current is null || current.Status == ToolApprovalStatus.Expired)
                {
                    // Gone, or expired because its heartbeat went stale: nobody answered.
                    await ResolveAsync(request.Id, "Expired: nobody answered in time.", CancellationToken.None);
                    return Expired("Nobody answered this request in time.");
                }

                if (current.Status == ToolApprovalStatus.Denied)
                {
                    await ResolveAsync(request.Id, "Denied by a person.", CancellationToken.None);
                    return new ToolApprovalOutcome(false, Message: "A person denied this request.");
                }

                if (current.Status == ToolApprovalStatus.Approved && _toolApprovalStore.Claim(request.Id, request.RequesterId))
                {
                    await ResolveAsync(request.Id, "Approved by a person.", CancellationToken.None);
                    return new ToolApprovalOutcome(true);
                }

                if (current.Status is not (ToolApprovalStatus.Pending or ToolApprovalStatus.Approved))
                {
                    // executing/done: the request already left the waiting states.
                    await ResolveAsync(request.Id, "Closed: the request is no longer waiting.", CancellationToken.None);
                    return Expired("This request is no longer waiting for an answer.");
                }

                if (_time.GetUtcNow() >= deadline)
                {
                    _toolApprovalStore.Expire(request.Id);
                    await ResolveAsync(request.Id, "Expired: nobody answered in time.", CancellationToken.None);
                    return Expired("Nobody answered this request in time.");
                }

                await Task.Delay(_poll, _time, ct);
            }
        }
        catch (OperationCanceledException)
        {
            // The caller went away, so no one is left to run the tool: the
            // request must not stay approvable. Rethrown, never swallowed.
            _toolApprovalStore.Expire(request.Id);
            await ResolveAsync(request.Id, "Cancelled: the caller went away.", CancellationToken.None);
            throw;
        }
    }

    /// <summary>
    /// Records the waiting request for the feed. Best-effort: a broken feed
    /// must never turn a filed approval into an error.
    /// </summary>
    private async Task PublishPendingAsync(ToolApprovalRequest request, CancellationToken ct)
    {
        if (_notificationPublisher is null) return;
        try
        {
            await _notificationPublisher.PublishAsync(new NotificationDraft(
                "approval_pending",
                NotificationLevel.Warning,
                "Approval waiting",
                $"'{request.Operation}' on '{request.ConnectionName}' wants to run. Approve or deny it in the dashboard.",
                "tool-approval",
                Link: "/dashboard/approvals",
                TargetId: request.Id,
                DedupeKey: "approval_pending:" + request.Id), ct);
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Could not record the pending-approval notification; the request itself is filed.");
        }
    }

    private async Task ResolveAsync(string targetId, string message, CancellationToken ct)
    {
        if (_notificationPublisher is null) return;
        try
        {
            await _notificationPublisher.ResolveAsync(targetId, message, ct);
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Could not resolve the notification for approval {RequestId}.", targetId);
        }
    }

    private static ToolApprovalOutcome Expired(string message)
        => new(false, Expired: true, Message: message);
}
