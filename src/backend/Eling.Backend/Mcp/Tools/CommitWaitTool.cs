using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;
using Eling.Core.Git;
using Eling.Core.CommitLease;
using Eling.Core.Notifications;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Server;

namespace Eling.Backend.Mcp.Tools;

/// <summary>
/// Server-side blocking wait for the commit slot on the current checkout and
/// branch. Polls the lease store until no live commit lease owned by a
/// different session exists (verdict green) or the total timeout elapses
/// (verdict red, with the holder's info). Does not take the lease: the caller
/// must still call <c>commit_lease</c> after a green verdict.
/// </summary>
/// <remarks>
/// Checkout is the working-copy root resolved via
/// <see cref="GitRepositoryResolver.ResolveWorkingCopyRoot"/> from the injected
/// working directory (default <see cref="Directory.GetCurrentDirectory"/>), so
/// leases taken from any subdirectory of a working copy key to that
/// working copy's root. A linked worktree keys by the worktree path,
/// distinct from the main checkout. A path outside every git repository
/// falls back to the working directory itself, keyed by that directory.
/// <para>
/// The branch is resolved from the optional <c>branch</c> argument, falling
/// back to discovery via <c>git branch --show-current</c>. When neither is
/// available (git missing, detached HEAD, or a non-git directory) the fail-safe
/// scope is every branch of the checkout: a foreign live commit lease on any
/// branch keeps the wait blocking.
/// </para>
/// <para>
/// Polling uses exponential backoff from
/// <paramref name="initial_interval_seconds"/>, doubling each poll and capped
/// at 20 seconds (the first poll included). The store is only read, never
/// mutated, and no store gate is held across the delay. Caller cancellation
/// propagates.
/// </para>
/// <para>
/// When <paramref name="total_timeout_seconds"/> is omitted, the wait limit is
/// derived from the active lease itself: the longest remaining TTL among the
/// foreign commit leases, plus one poll interval so the post-expiry sweep is
/// observed. The limit is fixed at the first poll that sees a foreign lease,
/// so a holder that keeps heartbeating past it ends the wait with a red
/// verdict and its holder info rather than blocking forever.
/// </para>
/// <para>
/// Green means the store reported no foreign live lease at poll time. The
/// store's read path treats I/O and lock failures as "no leases", so under a
/// broken store a green may result from a failed read rather than a genuinely
/// free slot; callers should not treat green as a hard guarantee when the
/// store itself is unhealthy.
/// </para>
/// </remarks>
[McpServerToolType]
public sealed class CommitWaitTool
{
    /// <summary>Upper bound for the backoff between polls.</summary>
    private static readonly TimeSpan MaxPollInterval = TimeSpan.FromSeconds(20);

    /// <summary>A wait shorter than this is normal contention, not worth a feed entry.</summary>
    private static readonly TimeSpan DefaultWaitNotificationThreshold = TimeSpan.FromSeconds(30);

    private readonly ICommitLeaseStore _commitLeaseStore;
    private readonly TimeProvider _timeProvider;
    private readonly string _cwd;
    private readonly ILogger<CommitWaitTool>? _logger;
    private readonly INotificationPublisher? _notifications;
    private readonly TimeSpan _waitNotificationThreshold;

    public CommitWaitTool(
        ICommitLeaseStore leaseStore,
        TimeProvider? timeProvider = null,
        string? cwd = null,
        ILogger<CommitWaitTool>? logger = null,
        INotificationPublisher? notifications = null,
        TimeSpan? waitNotificationThreshold = null)
    {
        _commitLeaseStore = leaseStore;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _cwd = Path.GetFullPath(string.IsNullOrWhiteSpace(cwd) ? Directory.GetCurrentDirectory() : cwd);
        _logger = logger;
        _notifications = notifications;
        _waitNotificationThreshold = waitNotificationThreshold ?? DefaultWaitNotificationThreshold;
    }

    // Parameter names below use snake_case deliberately: the MCP host passes
    // C# parameter names through to the wire schema unchanged, and the
    // commit_* tool surface is snake_case end to end.
    [McpServerTool(Name = "commit_wait"), Description("Wait server-side until no other session holds a live commit lease on this checkout and branch, then return green. Returns { verdict: 'green' | 'red', waited_seconds, holder?: {...}, hint? }. Green ends the wait without taking the lease - call commit_lease next. Red means the timeout elapsed while another session still holds the slot: attempt the lease again, and after 3 red waits in a row park the commit, report, and continue other work instead of waiting again. branch is optional and is discovered via git when omitted.")]
    public async Task<string> WaitAsync(
        [Description("The caller's stable identifier. Any non-blank string of at least 24 characters you choose - a slug, a UUID, or your host's session id; pass the same value on every call. If your identifier carries a date, put the date FIRST (e.g. 2026-11-15-...), never last, so plain lexical sorting matches chronological order. The format is not validated.")] string caller_id,
        [Description("Give up after this many seconds and return red. Optional; when omitted the limit is the active lease's remaining TTL plus one poll interval, so the wait lasts as long as the slot can plausibly stay held.")] double? total_timeout_seconds = null,
        [Description("First poll interval in seconds; doubles each poll, capped at 20 (values above 20 are clamped to 20). Default 5.")] double initial_interval_seconds = 5,
        [Description("Current branch of the checkout. Optional; discovered via git when omitted. Pass it to skip discovery (e.g. when git is unavailable).")] string? branch = null,
        CancellationToken cancellationToken = default)
    {
        if (!CommitLeaseToolHelpers.IsCallerIdPlausible(caller_id))
        {
            return CommitLeaseToolHelpers.Serialize(new CommitWaitError(CommitLeaseToolHelpers.CallerIdTooShortMessage(caller_id)));
        }

        if (total_timeout_seconds is { } explicitTimeout
            && (!double.IsFinite(explicitTimeout) || explicitTimeout <= 0))
        {
            return CommitLeaseToolHelpers.Serialize(new CommitWaitError("total_timeout_seconds must be a finite number greater than 0."));
        }

        if (!double.IsFinite(initial_interval_seconds) || initial_interval_seconds <= 0)
        {
            return CommitLeaseToolHelpers.Serialize(new CommitWaitError("initial_interval_seconds must be a finite number greater than 0."));
        }

        try
        {
            var caller = caller_id.Trim();
            var checkout = GitRepositoryResolver.ResolveWorkingCopyRoot(_cwd) ?? _cwd;
            var branchKey = string.IsNullOrWhiteSpace(branch)
                ? (await GitStatusReader.TryRead(checkout, _logger, cancellationToken))?.CurrentBranch
                : branch.Trim();
            branchKey = string.IsNullOrWhiteSpace(branchKey) ? null : branchKey.Trim();

            // Wall-clock, not the injected TimeProvider: the wait limit and the
            // reported waited_seconds are about real elapsed time, while the
            // TimeProvider keeps freshness semantics of lease ages deterministic.
            var started = Stopwatch.GetTimestamp();
            // Null until a foreign lease is seen: with no explicit limit the
            // wait window is derived from the lease's own remaining TTL.
            TimeSpan? timeout = total_timeout_seconds is { } explicitSeconds
                ? TimeSpan.FromSeconds(explicitSeconds)
                : null;
            var delay = TimeSpan.FromSeconds(initial_interval_seconds);
            if (delay > MaxPollInterval) delay = MaxPollInterval;
            // The first foreign holder seen, kept for the wait entry even when
            // the wait ends green because it was released.
            CommitLeaseRecord? waitedHolder = null;

            while (true)
            {
                // One read per poll serves the whole decision; the store sweeps
                // stale leases as part of ListActiveAsync. No gate is held across
                // the Task.Delay below.
                var activeLeases = await _commitLeaseStore.ListActiveAsync(checkout, null, cancellationToken);
                var foreignCommitLeases = activeLeases
                    .Where(l => l.Kind == CommitLeaseKind.Commit
                        && !string.Equals(l.CallerId, caller, StringComparison.Ordinal)
                        && CommitLeaseToolHelpers.BranchMatches(l.Branch, branchKey))
                    .OrderBy(l => l.Since)
                    .ToList();

                var elapsed = Stopwatch.GetElapsedTime(started);
                if (foreignCommitLeases.Count == 0)
                {
                    await PublishWaitAsync(waitedHolder, elapsed, cancellationToken);
                    return CommitLeaseToolHelpers.Serialize(new CommitWaitResult
                    {
                        Verdict = "green",
                        WaitedSeconds = WaitedSeconds(elapsed),
                        Holder = null,
                    });
                }

                waitedHolder ??= foreignCommitLeases[0];

                // Derived limit, fixed at the first poll that sees a foreign
                // lease: the longest remaining TTL plus one poll interval, so
                // the wait covers the moment the lease can expire and be
                // swept, and no longer. A holder that heartbeats past it ends
                // the wait red with holder info instead of blocking forever.
                if (timeout is null)
                {
                    var now = _timeProvider.GetUtcNow();
                    var longestRemaining = foreignCommitLeases
                        .Select(lease => RemainingLifetime(lease, now))
                        .Max();
                    timeout = longestRemaining + delay;
                }

                if (elapsed >= timeout.Value)
                {
                    await PublishWaitAsync(foreignCommitLeases[0], elapsed, cancellationToken);
                    return CommitLeaseToolHelpers.Serialize(new CommitWaitResult
                    {
                        Verdict = "red",
                        WaitedSeconds = WaitedSeconds(elapsed),
                        Holder = HolderInfoOf(foreignCommitLeases[0], _timeProvider.GetUtcNow()),
                        Hint = "Re-try the lease first; if this is the third red wait in a row, park the commit, report, and continue other work.",
                    });
                }

                var remaining = timeout.Value - elapsed;
                var sleep = delay < remaining ? delay : remaining;
                await Task.Delay(sleep, cancellationToken);
                delay = delay + delay > MaxPollInterval ? MaxPollInterval : delay + delay;
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The caller cancelled: propagate so the turn aborts normally.
            _logger?.LogDebug("commit_wait was cancelled by the caller (session {CallerId}).", caller_id);
            throw;
        }
        catch (Exception ex)
        {
            // The store's gate wait and its file I/O both throw; the caller gets
            // the repo's compact error shape, not an opaque host-level failure.
            _logger?.LogWarning(ex, "commit_wait failed for session {CallerId}.", caller_id);
            return CommitLeaseToolHelpers.Serialize(new CommitWaitError($"Could not wait for the commit lease: {ex.Message}"));
        }
    }

    private static double WaitedSeconds(TimeSpan elapsed)
        => Math.Round(elapsed.TotalSeconds, 3);

    /// <summary>How long the lease can stay live without another heartbeat; never negative.</summary>
    private static TimeSpan RemainingLifetime(CommitLeaseRecord lease, DateTimeOffset now)
    {
        var remaining = TimeSpan.FromSeconds(lease.TtlSeconds) - (now - lease.LastHeartbeat);
        return remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero;
    }

    private static HolderInfo HolderInfoOf(CommitLeaseRecord holder, DateTimeOffset now)
        => new()
        {
            HolderCallerId = holder.CallerId,
            Since = holder.Since,
            LeaseAgeSeconds = CommitLeaseToolHelpers.AgeSeconds(now, holder.Since),
            Description = CommitLeaseToolHelpers.NormalizeDescription(holder.Intent),
        };

    /// <summary>
    /// Records one low-priority entry when a wait ran long. The holder's lease
    /// id is the dedupe key, so repeated waits on one stuck lease refresh one
    /// entry instead of stacking. Born read, so it never raises the badge or
    /// reaches web push. Best-effort: a broken feed never fails the wait.
    /// </summary>
    private async Task PublishWaitAsync(CommitLeaseRecord? holder, TimeSpan elapsed, CancellationToken ct)
    {
        if (_notifications is null || holder is null || elapsed < _waitNotificationThreshold) return;
        try
        {
            var now = _timeProvider.GetUtcNow();
            var description = string.IsNullOrWhiteSpace(holder.Intent) ? "no description" : holder.Intent.Trim();
            await _notifications.PublishAsync(new NotificationDraft(
                "commit_lease_wait",
                NotificationLevel.Info,
                "Commit lease busy",
                $"Waited {Math.Max(0, (long)elapsed.TotalSeconds)}s for {holder.CallerId} - {description}",
                "commit-lease",
                Link: "/dashboard/commit-lease",
                TargetId: holder.LeaseId,
                DedupeKey: "commit_lease_wait:" + holder.LeaseId,
                CreatedAt: now,
                ReadAt: now), ct);
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Could not record the commit-wait notification for {LeaseId}.", holder.LeaseId);
        }
    }

    private sealed record CommitWaitResult
    {
        [JsonPropertyName("verdict")]
        public required string Verdict { get; init; }

        [JsonPropertyName("waited_seconds")]
        public required double WaitedSeconds { get; init; }

        [JsonPropertyName("holder")]
        public required HolderInfo? Holder { get; init; }

        /// <summary>Present on red: what to do instead of waiting again.</summary>
        [JsonPropertyName("hint")]
        public string? Hint { get; init; }
    }

    private sealed record CommitWaitError(
        [property: JsonPropertyName("error")]
        string Error);
}
