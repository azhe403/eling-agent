using System.Collections.Concurrent;
using System.Text.Json;

using Eling.Core.Approval;
using Eling.Core.Database;

namespace Eling.Core.Tests;

/// <summary>
/// The shared file-backed approval queue: one JSON document per machine,
/// guarded by a cross-process lock and replaced atomically, so several Eling
/// processes can file, decide and claim requests without losing each other's
/// writes. Time is injected, so staleness and the 24-hour retention are tested
/// without sleeping.
/// </summary>
public sealed class ToolApprovalStoreTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 8, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Create_Persists_Across_Instances()
    {
        // Arrange
        using var temp = new TempWorkspace();
        var request = Request("req-1", T0);

        // Act
        var created = new ToolApprovalStore(temp.Root, TimeProvider.System).Create(request);

        // Assert - a second store over the same directory sees what the first wrote.
        var reopened = new ToolApprovalStore(temp.Root, TimeProvider.System);
        Assert.Equal(request, created);
        Assert.Equal(request, reopened.Find("req-1"));
        Assert.Equal(request, Assert.Single(reopened.Pending()));
        Assert.Null(reopened.Find("missing"));
    }

    [Fact]
    public void Decide_Approve_Only_From_Pending_And_Sets_DecidedAt()
    {
        // Arrange
        using var temp = new TempWorkspace();
        var time = new ManualTimeProvider(T0);
        var store = new ToolApprovalStore(temp.Root, time);
        store.Create(Request("req-1", T0));
        store.Create(Request("req-2", T0));

        // Act - approve one from pending.
        var approved = store.Decide("req-1", approve: true, approval: "manual");

        // Assert
        Assert.True(approved);
        var request = store.Find("req-1");
        Assert.NotNull(request);
        Assert.Equal(ToolApprovalStatus.Approved, request.Status);
        Assert.Equal(T0, request.DecidedAt);
        Assert.Equal("manual", request.Approval);

        // A second decision changes nothing: only a pending request can be decided.
        Assert.False(store.Decide("req-1", approve: false, approval: null));
        Assert.Equal(ToolApprovalStatus.Approved, store.Find("req-1")!.Status);

        // Denying is the other pending transition, and a deny carries no approval.
        Assert.True(store.Decide("req-2", approve: false, approval: null));
        var denied = store.Find("req-2");
        Assert.NotNull(denied);
        Assert.Equal(ToolApprovalStatus.Denied, denied.Status);
        Assert.Equal(T0, denied.DecidedAt);
        Assert.Null(denied.Approval);

        // An unknown id is not an error, just no decision.
        Assert.False(store.Decide("missing", approve: true, approval: null));
    }

    [Fact]
    public void Decide_Rejects_A_Stale_Heartbeat()
    {
        // Arrange - the caller stopped heartbeating 16 s ago: a dead caller.
        using var temp = new TempWorkspace();
        var time = new ManualTimeProvider(T0);
        var store = new ToolApprovalStore(temp.Root, time);
        store.Create(Request("req-1", T0));
        time.Advance(TimeSpan.FromSeconds(16));

        // Act
        var approved = store.Decide("req-1", approve: true, approval: "manual");

        // Assert - the stale request is expired instead, and can never be approved.
        Assert.False(approved);
        var request = store.Find("req-1");
        Assert.NotNull(request);
        Assert.Equal(ToolApprovalStatus.Expired, request.Status);
        Assert.Equal(T0.AddSeconds(16), request.DecidedAt);
        Assert.False(store.Decide("req-1", approve: true, approval: "manual"));
        Assert.Equal(ToolApprovalStatus.Expired, store.Find("req-1")!.Status);

        // A heartbeat keeps a waiting request alive past the staleness window.
        store.Create(Request("req-2", time.GetUtcNow()));
        time.Advance(TimeSpan.FromSeconds(10));
        store.Heartbeat("req-2");
        time.Advance(TimeSpan.FromSeconds(10));
        Assert.True(store.Decide("req-2", approve: true, approval: "manual"));
    }

    [Fact]
    public void Claim_Only_From_Approved_And_Once()
    {
        // Arrange
        using var temp = new TempWorkspace();
        var time = new ManualTimeProvider(T0);
        var store = new ToolApprovalStore(temp.Root, time);
        store.Create(Request("req-1", T0));

        // A pending request cannot be claimed.
        Assert.False(store.Claim("req-1"));
        Assert.Equal(ToolApprovalStatus.Pending, store.Find("req-1")!.Status);

        // Approved: the requester claims it exactly once.
        Assert.True(store.Decide("req-1", approve: true, approval: "manual"));
        Assert.True(store.Claim("req-1"));
        Assert.Equal(ToolApprovalStatus.Executing, store.Find("req-1")!.Status);
        Assert.False(store.Claim("req-1"));

        // Executing completes to done; an unknown id is simply false.
        store.Complete("req-1");
        Assert.Equal(ToolApprovalStatus.Done, store.Find("req-1")!.Status);
        Assert.False(store.Claim("missing"));
    }

    [Fact]
    public void Claim_Refuses_A_Different_Requester()
    {
        // Arrange
        using var temp = new TempWorkspace();
        var time = new ManualTimeProvider(T0);
        var store = new ToolApprovalStore(temp.Root, time);
        store.Create(Request("req-1", T0, requesterId: "pid:1"));
        Assert.True(store.Decide("req-1", approve: true, approval: "manual"));

        // A different process cannot take it, and the state is untouched.
        Assert.False(store.Claim("req-1", "pid:2"));
        Assert.Equal(ToolApprovalStatus.Approved, store.Find("req-1")!.Status);

        // The process that filed it can.
        Assert.True(store.Claim("req-1", "pid:1"));
        Assert.Equal(ToolApprovalStatus.Executing, store.Find("req-1")!.Status);
    }

    [Fact]
    public void Expire_Leaves_A_Record_That_Cannot_Be_Approved()
    {
        // Arrange
        using var temp = new TempWorkspace();
        var time = new ManualTimeProvider(T0);
        var store = new ToolApprovalStore(temp.Root, time);
        store.Create(Request("req-1", T0));

        // Act
        store.Expire("req-1");

        // Assert - the record stays (the dashboard shows it), but it is terminal.
        var request = store.Find("req-1");
        Assert.NotNull(request);
        Assert.Equal(ToolApprovalStatus.Expired, request.Status);
        Assert.Equal(T0, request.DecidedAt);
        Assert.False(store.Decide("req-1", approve: true, approval: "manual"));
        Assert.Equal(ToolApprovalStatus.Expired, store.Find("req-1")!.Status);

        // Expiring an unknown id is a no-op, not an error.
        store.Expire("missing");
    }

    [Fact]
    public void Concurrent_Writers_Leave_Every_Request()
    {
        // Arrange - eight processes (separate store instances) file five
        // requests each at the same moment.
        using var temp = new TempWorkspace();
        var failures = new ConcurrentBag<Exception>();

        // Act
        Parallel.For(0, 8, worker =>
        {
            try
            {
                for (var i = 0; i < 5; i++)
                {
                    // Stamped now: a day-old request with no heartbeat is
                    // pruned as abandoned, and this test is about lost writes.
                    new ToolApprovalStore(temp.Root, TimeProvider.System)
                        .Create(Request($"req-{worker}-{i}", DateTimeOffset.UtcNow));
                }
            }
            catch (Exception ex)
            {
                failures.Add(ex);
            }
        });

        // Assert - no write was lost and the document is still whole.
        Assert.Empty(failures);
        var path = Path.Combine(temp.Root, "db-approvals.json");
        using var json = JsonDocument.Parse(File.ReadAllText(path));
        Assert.Equal(40, new ToolApprovalStore(temp.Root, TimeProvider.System).Pending().Count);
    }

    [Fact]
    public void Cleanup_Removes_Finished_Requests_Older_Than_24h()
    {
        // Arrange - one done, one denied, one still pending.
        using var temp = new TempWorkspace();
        var time = new ManualTimeProvider(T0);
        var store = new ToolApprovalStore(temp.Root, time);

        store.Create(Request("done-old", T0));
        store.Decide("done-old", approve: true, approval: "manual");
        store.Claim("done-old");
        store.Complete("done-old");

        store.Create(Request("denied-old", T0));
        store.Decide("denied-old", approve: false, approval: null);

        store.Create(Request("pending-old", T0));

        // Act - a day later, with the waiter still alive (a stale heartbeat
        // would make it prunable: it can never be approved then).
        time.Advance(TimeSpan.FromHours(25));
        store.Heartbeat("pending-old");
        store.Cleanup(time.GetUtcNow());

        // Assert - finished requests past the retention are gone; an unfinished
        // one with a live waiter stays however old, because someone may still
        // act on it.
        Assert.Null(store.Find("done-old"));
        Assert.Null(store.Find("denied-old"));
        Assert.NotNull(store.Find("pending-old"));

        // A finished request younger than a day is kept.
        store.Create(Request("denied-fresh", time.GetUtcNow()));
        store.Decide("denied-fresh", approve: false, approval: null);
        store.Cleanup(time.GetUtcNow());
        Assert.NotNull(store.Find("denied-fresh"));
    }

    [Fact]
    public void Create_Prunes_Finished_Requests_Older_Than_24h()
    {
        // Arrange
        using var temp = new TempWorkspace();
        var time = new ManualTimeProvider(T0);
        var store = new ToolApprovalStore(temp.Root, time);
        store.Create(Request("done-old", T0));
        store.Decide("done-old", approve: true, approval: "manual");
        store.Claim("done-old");
        store.Complete("done-old");
        store.Create(Request("pending-old", T0));

        // Act - the next Create prunes under its own lock; the waiter is
        // still alive, so its request is not prunable.
        time.Advance(TimeSpan.FromHours(25));
        store.Heartbeat("pending-old");
        store.Create(Request("fresh", time.GetUtcNow()));

        // Assert
        Assert.Null(store.Find("done-old"));
        Assert.NotNull(store.Find("pending-old"));
        Assert.NotNull(store.Find("fresh"));
    }

    [Fact]
    public void Create_Prunes_Executing_And_Abandoned_Requests()
    {
        // Arrange - three records that could never move again: an executing
        // one (the pipeline that claimed it has no way to complete it), an
        // approved one whose waiter died, and a pending one whose heartbeat
        // stopped (Decide expires a stale request instead of approving it).
        using var temp = new TempWorkspace();
        var time = new ManualTimeProvider(T0);
        var store = new ToolApprovalStore(temp.Root, time);

        store.Create(Request("executing-old", T0));
        store.Decide("executing-old", approve: true, approval: "manual");
        store.Claim("executing-old");

        store.Create(Request("approved-old", T0));
        store.Decide("approved-old", approve: true, approval: "manual");

        store.Create(Request("pending-abandoned", T0));

        // Act - a day later nothing heartbeated, so the next Create prunes.
        time.Advance(TimeSpan.FromHours(25));
        store.Create(Request("fresh", time.GetUtcNow()));

        // Assert - otherwise every approved mutation leaves a record behind
        // forever and the shared file is read, parsed and rewritten for them.
        Assert.Null(store.Find("executing-old"));
        Assert.Null(store.Find("approved-old"));
        Assert.Null(store.Find("pending-abandoned"));
        Assert.NotNull(store.Find("fresh"));
    }

    [Fact]
    public void Create_Keeps_A_Waiting_Request_With_A_Live_Heartbeat()
    {
        // Arrange - pending for over a day, but its caller is still alive.
        using var temp = new TempWorkspace();
        var time = new ManualTimeProvider(T0);
        var store = new ToolApprovalStore(temp.Root, time);
        store.Create(Request("pending-live", T0));

        // Act - the heartbeat is refreshed right before the pruning Create.
        time.Advance(TimeSpan.FromHours(25));
        store.Heartbeat("pending-live");
        store.Create(Request("fresh", time.GetUtcNow()));

        // Assert - a request a person can still approve is not pruned.
        Assert.NotNull(store.Find("pending-live"));
        Assert.NotNull(store.Find("fresh"));
    }

    [Fact]
    public void Grant_Save_Keeps_Existing_Grants_When_Operations_Only_Overlap()
    {
        // Arrange
        using var temp = new TempWorkspace();
        var time = new ManualTimeProvider(T0);
        var store = new ToolApprovalStore(temp.Root, time);
        var first = new ToolApprovalGrant("conn-1", ["redis.set", "redis.expire"], T0.AddMinutes(10), T0);
        store.SaveGrant(first);

        // Act - a newer grant overlaps on redis.set but names a different set.
        var second = new ToolApprovalGrant("conn-1", ["redis.set"], T0.AddMinutes(30), T0.AddMinutes(1));
        store.SaveGrant(second);

        // Assert - the older grant is untouched, and the new one is its own row.
        var grants = store.GrantsFor("conn-1");
        Assert.Equal(2, grants.Count);
        AssertGrant(first, grants[0]);
        AssertGrant(second, grants[1]);
    }

    [Fact]
    public void Grant_Save_Replaces_An_Existing_Grant_With_The_Same_Operations_In_Any_Order()
    {
        // Arrange
        using var temp = new TempWorkspace();
        var store = new ToolApprovalStore(temp.Root, new ManualTimeProvider(T0));
        store.SaveGrant(new ToolApprovalGrant("conn-1", ["redis.set", "redis.get"], T0.AddMinutes(10), T0));

        // Act - the same two operations, listed the other way round, with a later expiry.
        var second = new ToolApprovalGrant("conn-1", ["redis.get", "redis.set"], T0.AddMinutes(30), T0.AddMinutes(1));
        store.SaveGrant(second);

        // Assert - one row remains: the newer one.
        var grants = store.GrantsFor("conn-1");
        Assert.Single(grants);
        AssertGrant(second, grants[0]);
    }

    [Fact]
    public void Grant_Save_Nudges_CreatedAt_So_Every_Row_Of_A_Connection_Has_Its_Own_Instant()
    {
        // Arrange - two different grants of one connection with the same creation instant.
        using var temp = new TempWorkspace();
        var store = new ToolApprovalStore(temp.Root, new ManualTimeProvider(T0));
        var first = store.SaveGrant(new ToolApprovalGrant("conn-1", ["redis.set"], T0.AddMinutes(10), T0));

        // Act
        var second = store.SaveGrant(new ToolApprovalGrant("conn-1", ["redis.expire"], T0.AddMinutes(10), T0));

        // Assert - the second row is stored a tick later, and the two rows stay distinct.
        Assert.NotEqual(first.CreatedAt, second.CreatedAt);
        Assert.Equal(first.CreatedAt.AddTicks(1), second.CreatedAt);
        var grants = store.GrantsFor("conn-1");
        Assert.Equal(2, grants.Count);
        Assert.Equal(2, grants.Select(g => g.CreatedAt.UtcTicks).Distinct().Count());

        // Revoking by one instant removes exactly that row.
        Assert.True(store.RevokeGrant("conn-1", first.CreatedAt));
        AssertGrant(second, Assert.Single(store.GrantsFor("conn-1")));
    }

    [Fact]
    public void Grant_Save_Leaves_Other_Connections_And_Expired_Grants_Alone()
    {
        // Arrange
        using var temp = new TempWorkspace();
        var store = new ToolApprovalStore(temp.Root, new ManualTimeProvider(T0));

        // Act
        var other = new ToolApprovalGrant("conn-2", ["redis.delete"], T0.AddMinutes(10), T0);
        store.SaveGrant(other);
        store.SaveGrant(new ToolApprovalGrant("conn-1", ["redis.delete"], T0.AddMinutes(10), T0));

        // Assert - another connection is untouched, and an expired grant covers nothing.
        AssertGrant(other, Assert.Single(store.GrantsFor("conn-2")));
        Assert.Empty(store.GrantsFor("conn-3"));
        store.SaveGrant(new ToolApprovalGrant("conn-3", ["redis.set"], T0, T0.AddMinutes(-5)));
        Assert.Empty(store.GrantsFor("conn-3"));
    }

    [Fact]
    public void GrantsFor_Returns_Only_Live_Grants_And_Expired_Ones_Are_Pruned()
    {
        // Arrange - two grants on one connection, one shorter than the other.
        using var temp = new TempWorkspace();
        var time = new ManualTimeProvider(T0);
        var store = new ToolApprovalStore(temp.Root, time);
        store.SaveGrant(new ToolApprovalGrant("conn-1", ["redis.set"], T0.AddMinutes(10), T0));
        store.SaveGrant(new ToolApprovalGrant("conn-1", ["redis.expire"], T0.AddMinutes(60), T0.AddMinutes(1)));

        // Act - time passes the short one's expiry.
        time.Advance(TimeSpan.FromMinutes(15));

        // Assert - only the live grant is answered, and a save prunes the expired one from the file.
        Assert.Equal(new[] { "redis.expire" }, Assert.Single(store.GrantsFor("conn-1")).Operations);
        store.SaveGrant(new ToolApprovalGrant("conn-2", ["redis.set"], T0.AddMinutes(60), time.GetUtcNow()));
        Assert.Single(store.GrantsFor("conn-1"));
        Assert.DoesNotContain("redis.set", store.GrantsFor("conn-1").SelectMany(g => g.Operations));
    }

    [Fact]
    public void Revoke_Removes_Only_The_Grant_Created_At_The_Given_Instant()
    {
        // Arrange - two grants on one connection, created a tick apart so the instant matters.
        using var temp = new TempWorkspace();
        var time = new ManualTimeProvider(T0);
        var store = new ToolApprovalStore(temp.Root, time);
        var older = new ToolApprovalGrant("conn-1", ["redis.set"], T0.AddMinutes(30), T0.AddTicks(12345));
        var newer = new ToolApprovalGrant("conn-1", ["redis.expire"], T0.AddMinutes(30), T0.AddMinutes(1).AddTicks(6789));
        store.SaveGrant(older);
        store.SaveGrant(newer);

        // Act & Assert - a reopened store reads the instant back from the JSON file.
        var reopened = new ToolApprovalStore(temp.Root, time);
        Assert.False(reopened.RevokeGrant("conn-1", T0.AddTicks(1)));
        Assert.True(reopened.RevokeGrant("conn-1", reopened.GrantsFor("conn-1")[1].CreatedAt));
        AssertGrant(older, Assert.Single(store.GrantsFor("conn-1")));
        Assert.False(store.RevokeGrant("conn-2", T0));
    }

    [Fact]
    public void Revoke_Connection_Removes_All_Of_Its_Grants_And_Nothing_Else()
    {
        // Arrange
        using var temp = new TempWorkspace();
        var store = new ToolApprovalStore(temp.Root, new ManualTimeProvider(T0));
        store.SaveGrant(new ToolApprovalGrant("conn-1", ["redis.set"], T0.AddMinutes(10), T0));
        store.SaveGrant(new ToolApprovalGrant("conn-1", ["redis.expire"], T0.AddMinutes(10), T0.AddMinutes(1)));
        var other = new ToolApprovalGrant("conn-2", ["redis.delete"], T0.AddMinutes(10), T0);
        store.SaveGrant(other);

        // Act & Assert - the connection-wide revoke used when a connection changes.
        Assert.True(store.RevokeGrant("conn-1"));
        Assert.Empty(store.GrantsFor("conn-1"));
        Assert.False(store.RevokeGrant("conn-1"));
        AssertGrant(other, Assert.Single(store.GrantsFor("conn-2")));
    }

    [Fact]
    public void Settings_Default_When_File_Missing_And_RoundTrip()
    {
        // Arrange - no file yet.
        using var temp = new TempWorkspace();
        var store = new ToolApprovalStore(temp.Root, TimeProvider.System);

        // Assert - the default wait is served, not an error.
        Assert.Equal(ToolApprovalSettings.Default, store.Settings().WaitSeconds);

        // Act
        store.SaveSettings(new ToolApprovalSettings(90));

        // Assert - persisted for the next process.
        Assert.Equal(90, store.Settings().WaitSeconds);
        Assert.Equal(90, new ToolApprovalStore(temp.Root, TimeProvider.System).Settings().WaitSeconds);
    }

    [Fact]
    public void A_Corrupt_File_Is_Reported_And_Not_Overwritten_Silently()
    {
        // Arrange - a hand-edited or half-written document.
        using var temp = new TempWorkspace();
        var path = Path.Combine(temp.Root, "db-approvals.json");
        const string corrupt = "{ this is not the approval document";
        File.WriteAllText(path, corrupt);
        var store = new ToolApprovalStore(temp.Root, TimeProvider.System);

        // Act & Assert - both a read and a write report the path instead of
        // pretending the queue is empty.
        var fromRead = Assert.Throws<InvalidDataException>(() => store.Pending());
        Assert.Contains(path, fromRead.Message);

        var fromWrite = Assert.Throws<InvalidDataException>(() => store.Create(Request("req-1", T0)));
        Assert.Contains(path, fromWrite.Message);

        // The corrupt file is left for a person to fix - never silently replaced.
        Assert.Equal(corrupt, File.ReadAllText(path));
    }

    /// <summary>
    /// Compares a grant field by field: its <c>Operations</c> list compares by
    /// reference under record equality, so the record itself cannot be
    /// compared across the JSON round trip.
    /// </summary>
    private static void AssertGrant(ToolApprovalGrant expected, ToolApprovalGrant? actual)
    {
        Assert.NotNull(actual);
        Assert.Equal(expected.ConnectionId, actual.ConnectionId);
        Assert.Equal(expected.Operations, actual.Operations);
        Assert.Equal(expected.ExpiresAt, actual.ExpiresAt);
        Assert.Equal(expected.CreatedAt, actual.CreatedAt);
    }

    private static ToolApprovalRequest Request(
        string id,
        DateTimeOffset createdAt,
        DateTimeOffset? heartbeatAt = null,
        string status = ToolApprovalStatus.Pending,
        string? requesterId = null) => new(
            Id: id,
            Kind: ToolApprovalKind.Redis,
            Operation: "redis.set",
            ConnectionId: "conn-1",
            ConnectionName: "Local cache",
            Environment: DatabaseEnvironment.Development,
            Reason: "refresh a stale key",
            Payload: "SET session:42 {\"user\":\"ada\"}",
            Status: status,
            CreatedAt: createdAt,
            HeartbeatAt: heartbeatAt ?? createdAt,
            DecidedAt: null,
            Approval: null,
            RequesterId: requesterId);

    /// <summary>
    /// A clock the test moves by hand, so staleness and retention are exact
    /// and no test sleeps. Nested rather than a second top-level type: the
    /// repo keeps one type per file.
    /// </summary>
    private sealed class ManualTimeProvider(DateTimeOffset now) : TimeProvider
    {
        private DateTimeOffset _now = now;

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan by) => _now += by;
    }
}
