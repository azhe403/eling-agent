using System.Collections.Concurrent;
using Eling.Backend.Mcp.Tools;
using Eling.Core.CommitLease;
using Eling.Core.Notifications;
using Xunit;

namespace Eling.Backend.Tests;

/// <summary>
/// The waited-long entry: one low-priority feed record when a wait actually
/// blocked on a foreign holder, none for normal short contention, deduped by
/// the holder's lease id.
/// </summary>
public sealed class CommitWaitNotificationTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(), "eling-wait-notify-" + Guid.NewGuid().ToString("N"));
    private readonly RecordingPublisher _publisher = new();

    private JsonCommitLeaseStore NewStore() => new(Path.Combine(_root, "commit-leases.json"));

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    private async Task<CommitLeaseRecord> SeedForeignLeaseAsync()
    {
        Directory.CreateDirectory(_root);
        var now = DateTimeOffset.UtcNow;
        var lease = new CommitLeaseRecord
        {
            LeaseId = System.Ulid.NewUlid().ToString(),
            CallerId = "foreign-holder-000000000000000",
            Kind = CommitLeaseKind.Commit,
            Checkout = Path.GetFullPath(_root),
            Branch = null,
            Since = now.AddMinutes(-1),
            LastHeartbeat = now,
            TtlSeconds = 300,
            Paths = null,
            Intent = "another chat's work",
            LeaseToken = "foreign-token",
        };
        await NewStore().TryLeaseAsync(lease);
        return lease;
    }

    [Fact]
    public async Task LongWait_PublishesOneReadEntry()
    {
        var holder = await SeedForeignLeaseAsync();
        var tool = new CommitWaitTool(
            NewStore(),
            cwd: _root,
            notifications: _publisher,
            waitNotificationThreshold: TimeSpan.Zero);

        var result = await tool.WaitAsync(
            "waiter-session-00000000000000",
            total_timeout_seconds: 0.2,
            initial_interval_seconds: 0.05);

        Assert.Contains("\"verdict\":\"red\"", result);
        var entry = Assert.Single(_publisher.Entries);
        Assert.Equal("commit_lease_wait", entry.Kind);
        Assert.Equal(NotificationLevel.Info, entry.Level);
        Assert.NotNull(entry.ReadAt);
        Assert.Equal("commit_lease_wait:" + holder.LeaseId, entry.DedupeKey);
        Assert.Contains("foreign-holder", entry.Message);
    }

    [Fact]
    public async Task RepeatedWaits_OnTheSameHolder_UpsertOneKey()
    {
        var holder = await SeedForeignLeaseAsync();
        var tool = new CommitWaitTool(
            NewStore(),
            cwd: _root,
            notifications: _publisher,
            waitNotificationThreshold: TimeSpan.Zero);

        await tool.WaitAsync("waiter-session-00000000000000", total_timeout_seconds: 0.15, initial_interval_seconds: 0.05);
        await tool.WaitAsync("waiter-session-00000000000000", total_timeout_seconds: 0.15, initial_interval_seconds: 0.05);

        Assert.All(_publisher.Entries, entry =>
            Assert.Equal("commit_lease_wait:" + holder.LeaseId, entry.DedupeKey));
    }

    [Fact]
    public async Task ShortGreenWait_PublishesNothing()
    {
        Directory.CreateDirectory(_root);
        var tool = new CommitWaitTool(
            NewStore(),
            cwd: _root,
            notifications: _publisher,
            waitNotificationThreshold: TimeSpan.FromSeconds(30));

        var result = await tool.WaitAsync(
            "waiter-session-00000000000000",
            total_timeout_seconds: 1,
            initial_interval_seconds: 0.05);

        Assert.Contains("\"verdict\":\"green\"", result);
        Assert.Empty(_publisher.Entries);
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
}
