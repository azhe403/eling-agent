using System.Collections.Concurrent;
using Eling.Core.CommitLease;
using Eling.Core.Notifications;
using Xunit;

namespace Eling.Core.Tests;

/// <summary>
/// The lease store is the one place every lifecycle transition happens, so it
/// is where the feed entries are pinned: one entry per transition, unread only
/// while the lease is held, none for heartbeats, and a broken feed never fails the lease.
/// </summary>
public sealed class CommitLeaseNotificationTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(), "eling-lease-notify-" + Guid.NewGuid().ToString("N"));
    private readonly RecordingPublisher _publisher = new();

    private string StorePath => Path.Combine(_root, "commit-leases.json");

    private JsonCommitLeaseStore NewStore() => new(
        StorePath,
        timeProvider: TimeProvider.System,
        notifications: _publisher);

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    private static CommitLeaseRecord Candidate(
        string caller = "session-a-0000000000000000000",
        string? intent = "land the feature",
        DateTimeOffset? heartbeat = null,
        int ttl = 300) => new()
    {
        LeaseId = System.Ulid.NewUlid().ToString(),
        CallerId = caller,
        Kind = CommitLeaseKind.Commit,
        Checkout = @"C:\work\repo",
        Branch = "main",
        Since = (heartbeat ?? DateTimeOffset.UtcNow).AddMinutes(-1),
        LastHeartbeat = heartbeat ?? DateTimeOffset.UtcNow,
        TtlSeconds = ttl,
        Paths = null,
        Intent = intent,
        LeaseToken = "token-" + Guid.NewGuid().ToString("N"),
    };

    private static async Task WaitForAsync(Func<bool> condition)
    {
        for (var attempt = 0; attempt < 200 && !condition(); attempt++)
        {
            await Task.Delay(10);
        }

        Assert.True(condition(), "the expected notification did not arrive in time");
    }

    [Fact]
    public async Task Acquire_PublishesOneUnreadInfoEntry()
    {
        var store = NewStore();

        await store.TryLeaseAsync(Candidate());
        await WaitForAsync(() => _publisher.Entries.Count == 1);

        var entry = Assert.Single(_publisher.Entries);
        Assert.Equal("commit_lease_acquired", entry.Kind);
        Assert.Equal(NotificationLevel.Info, entry.Level);
        // Unread is what makes the web push dispatcher and the toasts pick it up.
        Assert.Null(entry.ReadAt);
        Assert.Equal("commit-lease", entry.Source);
        Assert.Equal("/dashboard/commit-lease", entry.Link);
        Assert.StartsWith("commit_lease:", entry.DedupeKey);
        Assert.EndsWith(":acquired", entry.DedupeKey);
        Assert.Contains("session-a", entry.Message);
        Assert.Contains("land the feature", entry.Message);
    }

    [Fact]
    public async Task Release_PublishesReleasedEntryWithHeldDuration()
    {
        var store = NewStore();
        var lease = Candidate();
        await store.TryLeaseAsync(lease);
        await WaitForAsync(() => _publisher.Entries.Count == 1);

        Assert.True(await store.ReleaseAsync(lease.CallerId, CommitLeaseKind.Commit, lease.LeaseToken));
        await WaitForAsync(() => _publisher.Entries.Count == 2);

        var entry = _publisher.Entries.Last();
        Assert.Equal("commit_lease_released", entry.Kind);
        Assert.Contains("held", entry.Message);
        Assert.EndsWith(":released", entry.DedupeKey);
        Assert.NotNull(entry.ReadAt);
    }

    [Theory]
    [InlineData("release")]
    [InlineData("force")]
    [InlineData("expire")]
    public async Task EndOfLease_MarksTheAcquiredEntryRead_AndKeepsItsText(string how)
    {
        var feed = new JsonNotificationStore(Path.Combine(_root, "notifications.json"));
        var store = new JsonCommitLeaseStore(StorePath, notifications: feed);
        var lease = how == "expire"
            ? Candidate(heartbeat: DateTimeOffset.UtcNow.AddMinutes(-10), ttl: 60)
            : Candidate();
        await store.TryLeaseAsync(lease);
        var acquired = Assert.Single((await feed.ListAsync(unreadOnly: true)).Notifications);

        if (how == "release") await store.ReleaseAsync(lease.CallerId, CommitLeaseKind.Commit, lease.LeaseToken);
        else if (how == "force") await store.ForceReleaseAsync(lease.LeaseId);
        else await store.ListActiveAsync(lease.Checkout, lease.Branch);

        var snapshot = await feed.ListAsync();
        Assert.Equal(0, snapshot.Unread);
        Assert.Equal(2, snapshot.Notifications.Count);
        Assert.Equal(acquired.Message, snapshot.Notifications.Single(n => n.Id == acquired.Id).Message);
    }

    [Fact]
    public async Task ForceRelease_PublishesReleasedEntry()
    {
        var store = NewStore();
        var lease = Candidate();
        await store.TryLeaseAsync(lease);
        await WaitForAsync(() => _publisher.Entries.Count == 1);

        Assert.True(await store.ForceReleaseAsync(lease.LeaseId));
        await WaitForAsync(() => _publisher.Entries.Count == 2);

        var entry = _publisher.Entries.Last();
        Assert.Equal("commit_lease_released", entry.Kind);
        Assert.Contains("forced", entry.Message);
    }

    [Fact]
    public async Task ExpirySweep_PublishesExpiredEntry()
    {
        var store = NewStore();
        // Heartbeat older than its TTL: the next read sweeps it as stale.
        await store.TryLeaseAsync(Candidate(heartbeat: DateTimeOffset.UtcNow.AddMinutes(-10), ttl: 60));
        await WaitForAsync(() => _publisher.Entries.Count == 1);

        await store.ListActiveAsync(@"C:\work\repo", "main");
        await WaitForAsync(() => _publisher.Entries.Count == 2);

        var entry = _publisher.Entries.Last();
        Assert.Equal("commit_lease_expired", entry.Kind);
        Assert.EndsWith(":expired", entry.DedupeKey);
        Assert.NotNull(entry.ReadAt);
    }

    [Fact]
    public async Task Heartbeat_PublishesNothing()
    {
        var store = NewStore();
        var lease = Candidate();
        await store.TryLeaseAsync(lease);
        await WaitForAsync(() => _publisher.Entries.Count == 1);

        Assert.True(await store.HeartbeatAsync(lease.LeaseId, lease.CallerId, lease.LeaseToken));
        await Task.Delay(100);

        Assert.Single(_publisher.Entries);
    }

    [Fact]
    public async Task PublisherThrows_DoesNotFailTheLease()
    {
        var store = new JsonCommitLeaseStore(StorePath, notifications: new ThrowingPublisher());

        var conflict = await store.TryLeaseAsync(Candidate());

        Assert.Null(conflict);
        Assert.Single(await store.ListActiveAsync(@"C:\work\repo", "main"));
    }

    private sealed class RecordingPublisher : INotificationPublisher
    {
        private readonly ConcurrentQueue<NotificationDraft> _entries = new();

        public IReadOnlyList<NotificationDraft> Entries => _entries.ToList();

        public Task PublishAsync(NotificationDraft draft, CancellationToken ct = default)
        {
            _entries.Enqueue(draft);
            return Task.CompletedTask;
        }

        public Task ResolveAsync(string targetId, string message, CancellationToken ct = default) =>
            Task.CompletedTask;
    }

    private sealed class ThrowingPublisher : INotificationPublisher
    {
        public Task PublishAsync(NotificationDraft draft, CancellationToken ct = default) =>
            throw new InvalidOperationException("the feed is down");

        public Task ResolveAsync(string targetId, string message, CancellationToken ct = default) =>
            Task.CompletedTask;
    }
}
