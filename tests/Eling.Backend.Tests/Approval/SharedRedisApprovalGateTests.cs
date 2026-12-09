using System.Text.Json;
using Eling.Backend.Approval;
using Eling.Core.Approval;
using Eling.Core.Database;

namespace Eling.Backend.Tests.Approval;

/// <summary>
/// The adapter between the Redis mutation pipeline and the shared approval
/// queue: what it files for one Redis request, how it shapes the payload the
/// Approvals page renders, and how the queue's answer maps back to the
/// pipeline's approved / auto / expired outcome.
///
/// <para>
/// The store is faked here on purpose - the real store's cross-process file
/// behavior is covered by its own tests. This adapter only has to prove the
/// translation, including that it stamps both timestamps itself, because the
/// store's <c>Create</c> leaves the heartbeat alone.
/// </para>
/// </summary>
public sealed class SharedRedisApprovalGateTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 8, 10, 30, 0, TimeSpan.Zero);

    private readonly RecordingApprovalGate _gate = new();

    private SharedRedisApprovalGate NewGate() => new(_gate, new FixedTimeProvider(Now));

    private static RedisDatabaseIndex Database(int value)
    {
        Assert.True(RedisDatabaseIndex.TryCreate(value, out var index));
        return index;
    }

    private static RedisApprovalRequest SetRequest() => new(
        RedisApprovalOperations.Set,
        "conn-1",
        "Redis Dev",
        DatabaseEnvironment.Development,
        Database(3),
        "session:42",
        "tok…",
        60,
        Persist: false,
        "debugging the session token");

    private static RedisApprovalRequest ExpireRequest() => new(
        RedisApprovalOperations.Expire,
        "conn-1",
        "Redis Dev",
        DatabaseEnvironment.Staging,
        Database(0),
        "session:42",
        ValuePreview: null,
        TtlSeconds: null,
        Persist: true,
        "keep the session forever");

    [Fact]
    public async Task Maps_Request_Fields_Into_The_Queue_Request()
    {
        await NewGate().RequestAsync(SetRequest());

        var queued = Assert.IsType<ToolApprovalRequest>(_gate.LastRequest);
        Assert.True(Ulid.TryParse(queued.Id, out _));
        Assert.Equal(ToolApprovalKind.Redis, queued.Kind);
        Assert.Equal(RedisApprovalOperations.Set, queued.Operation);
        Assert.Equal("conn-1", queued.ConnectionId);
        Assert.Equal("Redis Dev", queued.ConnectionName);
        Assert.Equal(DatabaseEnvironment.Development, queued.Environment);
        Assert.Equal("debugging the session token", queued.Reason);
        Assert.Equal(ToolApprovalStatus.Pending, queued.Status);
        Assert.Equal(Now, queued.CreatedAt);
        // The store's Create does not stamp the heartbeat, so the adapter must.
        Assert.Equal(Now, queued.HeartbeatAt);
        Assert.Null(queued.DecidedAt);
        Assert.Null(queued.Approval);
    }

    [Fact]
    public async Task Payload_Carries_The_Redis_Fields_As_Json()
    {
        await NewGate().RequestAsync(SetRequest());

        using var payload = JsonDocument.Parse(_gate.LastRequest!.Payload);
        var fields = payload.RootElement;
        Assert.Equal(3, fields.GetProperty("database").GetInt32());
        Assert.Equal("session:42", fields.GetProperty("key").GetString());
        Assert.Equal("tok…", fields.GetProperty("valuePreview").GetString());
        Assert.Equal(60, fields.GetProperty("ttlSeconds").GetInt32());
        Assert.False(fields.GetProperty("persist").GetBoolean());

        // A field that does not apply is omitted, not written as null.
        await NewGate().RequestAsync(ExpireRequest());

        using var expirePayload = JsonDocument.Parse(_gate.LastRequest!.Payload);
        var expireFields = expirePayload.RootElement;
        Assert.False(expireFields.TryGetProperty("valuePreview", out _));
        Assert.False(expireFields.TryGetProperty("ttlSeconds", out _));
        Assert.True(expireFields.GetProperty("persist").GetBoolean());
    }

    [Fact]
    public async Task Approved_Maps_To_Approved_With_Auto()
    {
        _gate.Outcome = new ToolApprovalOutcome(true, Auto: true);
        Assert.Equal(new RedisApprovalOutcome(true, true, false), await NewGate().RequestAsync(SetRequest()));

        _gate.Outcome = new ToolApprovalOutcome(true);
        Assert.Equal(new RedisApprovalOutcome(true, false, false), await NewGate().RequestAsync(SetRequest()));
    }

    [Fact]
    public async Task Denied_Maps_To_Not_Approved()
    {
        _gate.Outcome = new ToolApprovalOutcome(false, Message: "A person denied this request.");

        Assert.Equal(new RedisApprovalOutcome(false, false, false), await NewGate().RequestAsync(SetRequest()));
    }

    [Fact]
    public async Task Expired_Maps_To_Expired()
    {
        _gate.Outcome = new ToolApprovalOutcome(false, Expired: true, Message: "Nobody answered in time.");

        Assert.Equal(new RedisApprovalOutcome(false, false, true), await NewGate().RequestAsync(SetRequest()));
    }

    /// <summary>Captures what the adapter filed and answers with the configured outcome.</summary>
    private sealed class RecordingApprovalGate : IToolApprovalGate
    {
        public ToolApprovalRequest? LastRequest { get; private set; }

        public ToolApprovalOutcome Outcome { get; set; } = new(true);

        public Task<ToolApprovalOutcome> RequestAsync(ToolApprovalRequest request, CancellationToken ct)
        {
            LastRequest = request;
            return Task.FromResult(Outcome);
        }
    }

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
