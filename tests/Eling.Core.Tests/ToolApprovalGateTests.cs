using Eling.Core.Approval;
using Eling.Core.Database;
using Eling.Core.Notifications;

namespace Eling.Core.Tests;

/// <summary>
/// The waiting approval gate: one tool call goes in front of the shared queue
/// and comes back with an answer - a standing grant, a person's decision, or
/// nobody answering in time. A fake store scripts the queue and a clock the
/// test steps drives the wait limit, so no test sleeps.
/// </summary>
public sealed class ToolApprovalGateTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 8, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Grant_Covering_The_Operation_Approves_Without_A_Request()
    {
        // Arrange - the connection's grant names exactly this operation.
        var time = new SteppingTimeProvider(T0);
        var store = new FakeStore
        {
            Grants = { new ToolApprovalGrant("conn-1", ["redis.set"], T0.AddMinutes(10), T0) },
        };
        var gate = new ToolApprovalGate(store, time);

        // Act
        var outcome = await gate.RequestAsync(Request(), CancellationToken.None);

        // Assert - an auto approval, and nothing was filed.
        Assert.True(outcome.Approved);
        Assert.True(outcome.Auto);
        Assert.False(outcome.Expired);
        Assert.Empty(store.Created);

        // The grant was consulted for the request's connection.
        Assert.Equal(["conn-1"], store.GrantQueries);
    }

    [Fact]
    public async Task Any_Live_Grant_Of_The_Connection_Covering_The_Operation_Approves()
    {
        // Arrange - an older grant names another operation; a newer one names this.
        var time = new SteppingTimeProvider(T0);
        var store = new FakeStore
        {
            Grants =
            {
                new ToolApprovalGrant("conn-1", ["redis.get"], T0.AddMinutes(30), T0),
                new ToolApprovalGrant("conn-1", ["redis.set"], T0.AddMinutes(10), T0.AddMinutes(1)),
            },
        };
        var gate = new ToolApprovalGate(store, time);

        // Act
        var outcome = await gate.RequestAsync(Request(), CancellationToken.None);

        // Assert - the second grant answers; nothing was filed.
        Assert.True(outcome.Auto);
        Assert.Empty(store.Created);
    }

    [Fact]
    public async Task Expired_Grant_Of_The_Connection_Does_Not_Approve()
    {
        // Arrange - the only grant covering the operation has expired.
        var time = new SteppingTimeProvider(T0);
        var store = new FakeStore
        {
            Grants = { new ToolApprovalGrant("conn-1", ["redis.set"], T0, T0.AddMinutes(-5)) },
        };
        store.Statuses.Enqueue(ToolApprovalStatus.Denied);
        var gate = new ToolApprovalGate(store, time);

        // Act
        var outcome = await gate.RequestAsync(Request(), CancellationToken.None);

        // Assert - it asked a person instead.
        Assert.Single(store.Created);
        Assert.False(outcome.Auto);
    }

    [Fact]
    public async Task Grant_For_Another_Operation_Still_Asks()
    {
        // Arrange - the grant names a different operation on the same connection.
        var time = new SteppingTimeProvider(T0);
        var store = new FakeStore
        {
            Grants = { new ToolApprovalGrant("conn-1", ["redis.get"], T0.AddMinutes(10), T0) },
        };
        store.Statuses.Enqueue(ToolApprovalStatus.Denied); // a person ends the wait
        var gate = new ToolApprovalGate(store, time);

        // Act
        var outcome = await gate.RequestAsync(Request(), CancellationToken.None);

        // Assert - a request was filed, and the answer is not an auto approval.
        Assert.Single(store.Created);
        Assert.False(outcome.Auto);
        Assert.False(outcome.Approved);
    }

    [Fact]
    public async Task Approved_Request_Returns_Manual_Approval()
    {
        // Arrange - no grant; a person approves the filed request.
        var time = new SteppingTimeProvider(T0);
        var store = new FakeStore();
        store.Statuses.Enqueue(ToolApprovalStatus.Approved);
        var gate = new ToolApprovalGate(store, time);

        // Act
        var outcome = await gate.RequestAsync(Request(), CancellationToken.None);

        // Assert - approved by a person, not automatically, and claimed once.
        Assert.True(outcome.Approved);
        Assert.False(outcome.Auto);
        Assert.False(outcome.Expired);
        Assert.Equal(["req-1"], store.Claimed);
    }

    [Fact]
    public async Task Denied_Request_Returns_Denied()
    {
        // Arrange
        var time = new SteppingTimeProvider(T0);
        var store = new FakeStore();
        store.Statuses.Enqueue(ToolApprovalStatus.Denied);
        var gate = new ToolApprovalGate(store, time);

        // Act
        var outcome = await gate.RequestAsync(Request(), CancellationToken.None);

        // Assert - a denial is an answer, not a timeout: nothing is expired.
        Assert.False(outcome.Approved);
        Assert.False(outcome.Expired);
        Assert.Empty(store.Expired);
        Assert.Empty(store.Claimed);
    }

    [Fact]
    public async Task A_Request_Expired_While_Waiting_Returns_Expired()
    {
        // Arrange - the store expired the request (its caller looked dead), so
        // the answer is "nobody answered", never an approval.
        var time = new SteppingTimeProvider(T0);
        var store = new FakeStore();
        store.Statuses.Enqueue(ToolApprovalStatus.Expired);
        var gate = new ToolApprovalGate(store, time);

        // Act
        var outcome = await gate.RequestAsync(Request(), CancellationToken.None);

        // Assert - an expiry, and nothing was claimed for execution.
        Assert.False(outcome.Approved);
        Assert.True(outcome.Expired);
        Assert.Empty(store.Claimed);
    }

    [Fact]
    public async Task Wait_Exceeded_Expires_The_Request()
    {
        // Arrange - the shortest wait a person can choose, and nobody answers.
        var time = new SteppingTimeProvider(T0);
        var store = new FakeStore { Wait = new ToolApprovalSettings(ToolApprovalSettings.Min) };
        var gate = new ToolApprovalGate(store, time, poll: TimeSpan.FromSeconds(1));

        // Act - each poll steps the clock, so the wait limit is reached naturally.
        var outcome = await gate.RequestAsync(Request(), CancellationToken.None);

        // Assert - expired, and the request was taken out of the queue.
        Assert.False(outcome.Approved);
        Assert.True(outcome.Expired);
        Assert.Equal(["req-1"], store.Expired);

        // The wait limit came from the store's settings (10 s), not the 50 s
        // default: the clock stopped on the deadline, not later.
        Assert.Equal(T0.AddSeconds(ToolApprovalSettings.Min), time.GetUtcNow());
    }

    [Fact]
    public async Task Cancellation_Expires_The_Request_Then_Throws()
    {
        // Arrange - the caller cancels while the request is waiting.
        using var cts = new CancellationTokenSource();
        var time = new SteppingTimeProvider(T0);
        var store = new FakeStore { OnFind = cts.Cancel };
        var gate = new ToolApprovalGate(store, time, poll: TimeSpan.FromMilliseconds(10));

        // Act & Assert - the wait ends as a cancellation, not as an answer.
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => gate.RequestAsync(Request(), cts.Token));
        Assert.Equal(["req-1"], store.Expired);
    }

    [Fact]
    public async Task Production_Never_Auto_Approves_From_A_Grant()
    {
        // Arrange - a covering grant, but the connection is Production now.
        // Grants are not revoked when a connection's environment changes, so
        // one made while it was Development would otherwise auto-allow a
        // production mutation - which the spec forbids.
        var time = new SteppingTimeProvider(T0);
        var store = new FakeStore
        {
            Grants = { new ToolApprovalGrant("conn-1", ["redis.set"], T0.AddMinutes(10), T0) },
        };
        store.Statuses.Enqueue(ToolApprovalStatus.Approved); // a person answers
        var gate = new ToolApprovalGate(store, time);

        // Act
        var outcome = await gate.RequestAsync(Request(DatabaseEnvironment.Production), CancellationToken.None);

        // Assert - a normal request was filed and approved manually, never auto.
        Assert.True(outcome.Approved);
        Assert.False(outcome.Auto);
        Assert.Single(store.Created);
        Assert.Equal(["req-1"], store.Claimed);
    }

    [Fact]
    public async Task Filed_Request_Is_Normalized_With_The_Gate_Clock()
    {
        // Arrange - a caller that forgot the stamps and left a non-pending
        // status: Decide would read its heartbeat as stale and expire it at
        // once instead of approving it.
        var time = new SteppingTimeProvider(T0);
        var store = new FakeStore();
        store.Statuses.Enqueue(ToolApprovalStatus.Approved);
        var gate = new ToolApprovalGate(store, time);
        var unstamped = Request() with
        {
            Status = ToolApprovalStatus.Approved,
            CreatedAt = default,
            HeartbeatAt = default,
        };

        // Act
        var outcome = await gate.RequestAsync(unstamped, CancellationToken.None);

        // Assert - what was filed is pending and stamped by the gate's clock.
        Assert.True(outcome.Approved);
        var filed = Assert.Single(store.Created);
        Assert.Equal(ToolApprovalStatus.Pending, filed.Status);
        Assert.Equal(T0, filed.CreatedAt);
        Assert.Equal(T0, filed.HeartbeatAt);
    }

    [Fact]
    public async Task Filed_Request_Publishes_Pending_Notification()
    {
        // Arrange - no grant; the request is filed and then denied.
        var time = new SteppingTimeProvider(T0);
        var store = new FakeStore();
        store.Statuses.Enqueue(ToolApprovalStatus.Denied);
        var publisher = new RecordingPublisher();
        var gate = new ToolApprovalGate(store, time, notifications: publisher);

        // Act
        await gate.RequestAsync(Request(), CancellationToken.None);

        // Assert - one pending entry, keyed so a re-file upserts instead of duplicating.
        var draft = Assert.Single(publisher.Published);
        Assert.Equal("approval_pending", draft.Kind);
        Assert.Equal(NotificationLevel.Warning, draft.Level);
        Assert.Equal("req-1", draft.TargetId);
        Assert.Equal("approval_pending:req-1", draft.DedupeKey);
        Assert.Equal("/dashboard/approvals", draft.Link);
    }

    [Fact]
    public async Task Denied_Request_Resolves_Its_Notification()
    {
        var time = new SteppingTimeProvider(T0);
        var store = new FakeStore();
        store.Statuses.Enqueue(ToolApprovalStatus.Denied);
        var publisher = new RecordingPublisher();
        var gate = new ToolApprovalGate(store, time, notifications: publisher);

        await gate.RequestAsync(Request(), CancellationToken.None);

        Assert.Contains(publisher.Resolved, r => r.TargetId == "req-1" && r.Message.Contains("Denied"));
    }

    [Fact]
    public async Task Approved_Request_Resolves_Its_Notification()
    {
        var time = new SteppingTimeProvider(T0);
        var store = new FakeStore();
        store.Statuses.Enqueue(ToolApprovalStatus.Approved);
        var publisher = new RecordingPublisher();
        var gate = new ToolApprovalGate(store, time, notifications: publisher);

        await gate.RequestAsync(Request(), CancellationToken.None);

        Assert.Contains(publisher.Resolved, r => r.TargetId == "req-1" && r.Message.Contains("Approved"));
    }

    [Fact]
    public async Task Gate_StoreThrows_StillReturnsApproval()
    {
        // The feed is best-effort: a broken publisher must not fail the approval.
        var time = new SteppingTimeProvider(T0);
        var store = new FakeStore();
        store.Statuses.Enqueue(ToolApprovalStatus.Approved);
        var gate = new ToolApprovalGate(store, time, notifications: new ThrowingPublisher());

        var outcome = await gate.RequestAsync(Request(), CancellationToken.None);

        Assert.True(outcome.Approved);
    }

    private static ToolApprovalRequest Request(
        DatabaseEnvironment environment = DatabaseEnvironment.Development) => new(
        Id: "req-1",
        Kind: ToolApprovalKind.Redis,
        Operation: "redis.set",
        ConnectionId: "conn-1",
        ConnectionName: "Local cache",
        Environment: environment,
        Reason: "refresh a stale key",
        Payload: "SET session:42 {\"user\":\"ada\"}",
        Status: ToolApprovalStatus.Pending,
        CreatedAt: T0,
        HeartbeatAt: T0,
        DecidedAt: null,
        Approval: null);

    /// <summary>
    /// The shared queue with its answers scripted: the grant, the wait limit
    /// and the statuses are what the test sets, and every call the gate makes
    /// is recorded so the test can assert on it.
    /// </summary>
    private sealed class FakeStore : IToolApprovalStore
    {
        private ToolApprovalRequest? _current;

        public ToolApprovalSettings Wait { get; set; } = new(ToolApprovalSettings.Default);

        public List<ToolApprovalGrant> Grants { get; } = [];

        public Queue<string> Statuses { get; } = new();

        public Action? OnFind { get; set; }

        public List<ToolApprovalRequest> Created { get; } = [];

        public List<string> GrantQueries { get; } = [];

        public List<string> Heartbeats { get; } = [];

        public List<string> Claimed { get; } = [];

        public List<string> Expired { get; } = [];

        public ToolApprovalSettings Settings() => Wait;

        public IReadOnlyList<ToolApprovalGrant> GrantsFor(string connectionId)
        {
            GrantQueries.Add(connectionId);
            return Grants;
        }

        public ToolApprovalRequest Create(ToolApprovalRequest request)
        {
            Created.Add(request);
            _current = request;
            return request;
        }

        public ToolApprovalRequest? Find(string id)
        {
            OnFind?.Invoke();
            if (Statuses.Count > 0 && _current is not null)
            {
                _current = _current with { Status = Statuses.Dequeue() };
            }

            return _current;
        }

        public void Heartbeat(string id) => Heartbeats.Add(id);

        public bool Claim(string id, string? requesterId = null)
        {
            Claimed.Add(id);
            return _current?.Status == ToolApprovalStatus.Approved;
        }

        public void Expire(string id)
        {
            Expired.Add(id);
            if (_current is not null && _current.Status is ToolApprovalStatus.Pending or ToolApprovalStatus.Approved)
            {
                _current = _current with { Status = ToolApprovalStatus.Expired };
            }
        }

        public IReadOnlyList<ToolApprovalRequest> Pending() => throw new NotSupportedException();

        public bool Decide(string id, bool approve, string? approval) => throw new NotSupportedException();

        public void Complete(string id) => throw new NotSupportedException();

        public ToolApprovalGrant SaveGrant(ToolApprovalGrant grant) => throw new NotSupportedException();

        public bool RevokeGrant(string connectionId) => throw new NotSupportedException();

        public bool RevokeGrant(string connectionId, DateTimeOffset createdAt) => throw new NotSupportedException();

        public void SaveSettings(ToolApprovalSettings settings) => throw new NotSupportedException();

        public void Cleanup(DateTimeOffset now) => throw new NotSupportedException();
    }

    /// <summary>
    /// A clock the test controls. Reading is exact; a timer - the gate's poll
    /// delay - fires at once but first moves the clock forward by its due time,
    /// so the waiting loop runs through its polls instantly and the wait limit
    /// is reached naturally, with no test sleeping.
    /// </summary>
    private sealed class SteppingTimeProvider(DateTimeOffset now) : TimeProvider
    {
        private readonly object _sync = new();
        private DateTimeOffset _now = now;

        public override DateTimeOffset GetUtcNow()
        {
            lock (_sync) return _now;
        }

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = new SteppingTimer(this, callback, state);
            timer.Change(dueTime, period);
            return timer;
        }

        private void Advance(TimeSpan by)
        {
            lock (_sync) _now += by;
        }

        private sealed class SteppingTimer(
            SteppingTimeProvider owner,
            TimerCallback callback,
            object? state) : ITimer
        {
            public bool Change(TimeSpan dueTime, TimeSpan period)
            {
                if (dueTime == Timeout.InfiniteTimeSpan) return true;

                // Fire off the caller's thread: the await continuation must not
                // run inside this call.
                ThreadPool.QueueUserWorkItem(_ =>
                {
                    owner.Advance(dueTime);
                    callback(state);
                });
                return true;
            }

            public void Dispose()
            {
            }

            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }

    /// <summary>Records every feed call so the test can assert on the drafts.</summary>
    private sealed class RecordingPublisher : INotificationPublisher
    {
        public List<NotificationDraft> Published { get; } = [];

        public List<(string TargetId, string Message)> Resolved { get; } = [];

        public Task PublishAsync(NotificationDraft draft, CancellationToken ct = default)
        {
            Published.Add(draft);
            return Task.CompletedTask;
        }

        public Task ResolveAsync(string targetId, string message, CancellationToken ct = default)
        {
            Resolved.Add((targetId, message));
            return Task.CompletedTask;
        }
    }

    private sealed class ThrowingPublisher : INotificationPublisher
    {
        public Task PublishAsync(NotificationDraft draft, CancellationToken ct = default) =>
            throw new InvalidOperationException("store is down");

        public Task ResolveAsync(string targetId, string message, CancellationToken ct = default) =>
            throw new InvalidOperationException("store is down");
    }
}
