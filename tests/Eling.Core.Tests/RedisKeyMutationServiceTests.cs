using Eling.Core.Audit;
using Eling.Core.Database;
using StackExchange.Redis;

namespace Eling.Core.Tests;

/// <summary>
/// The Redis mutation pipelines (<c>redis_set</c>, <c>redis_expire</c>,
/// <c>redis_delete</c>): guards, connection eligibility, the existing-type
/// check, the approval gate, the post-approval re-check, the command, the
/// cache eviction and the audit entry.
///
/// Every test stands hand-written fakes in front of the service, so what is
/// pinned is the order of the pipeline - which refusal happens before the
/// gate, which check happens after it - and the fact that a refused or denied
/// request never reaches the runner.
/// </summary>
public sealed class RedisKeyMutationServiceTests
{
    private static DatabaseConnection Connection(
        DatabaseEnvironment environment = DatabaseEnvironment.Development,
        bool allowSet = true,
        bool allowExpire = false,
        bool allowDelete = false,
        DatabaseProvider provider = DatabaseProvider.Redis,
        bool readOnly = false) =>
        new(
            Id: "c1",
            Name: "cache",
            Provider: provider,
            ConnectionString: "localhost:6379",
            Environment: environment,
            AllowAgentMutations: false,
            RequireApprovalForMutations: true,
            CreatedAt: DateTimeOffset.UtcNow,
            LastConnectedAt: null,
            AllowRedisSet: allowSet,
            AllowRedisExpire: allowExpire,
            AllowRedisDelete: allowDelete,
            ReadOnly: readOnly);

    private static RedisDatabaseIndex Database0()
    {
        RedisDatabaseIndex.TryCreate(0, out var db);
        return db;
    }

    /// <summary>
    /// One test's wired-up service and its doubles. <paramref name="onReRead"/>
    /// is what the store answers after approval - by default the same row the
    /// request started with.
    /// </summary>
    private static Harness NewHarness(
        DatabaseConnection? connection = null,
        DatabaseConnection? onReRead = null)
    {
        connection ??= Connection();
        var runner = new FakeRunner();
        var gate = new FakeGate();
        var cache = new FakeCache();
        var store = new FakeStore(onReRead ?? connection);
        var read = new FakeRead();
        var audit = new FakeAudit();
        var service = new RedisKeyMutationService(runner, gate, cache, store, read, audit);
        return new Harness(service, connection, runner, gate, cache, store, read, audit);
    }

    /// <summary>A harness whose connection grants expire, the operation under test.</summary>
    private static Harness NewExpireHarness() => NewHarness(Connection(allowExpire: true));

    /// <summary>A harness whose connection grants delete, the operation under test.</summary>
    private static Harness NewDeleteHarness() => NewHarness(Connection(allowDelete: true));

    /// <summary>An inspection result whose preview holds one entry.</summary>
    private static KeyInspectResult Inspection(string type, string value, bool truncated = false) =>
        new(
            Key: "k",
            Type: type,
            TtlSeconds: -1,
            ExpiresAt: null,
            Length: value.Length,
            Encoding: null,
            Preview: new KeyInspectPreview(type, [new KeyInspectEntry(null, value)], truncated));

    // --- argument guards ------------------------------------------------------

    [Fact]
    public async Task Set_Refuses_Blank_Key()
    {
        var harness = NewHarness();

        var result = await harness.Service.SetAsync(
            harness.Connection, Database0(), "  ", "v", null, "debug a stale key");

        Assert.Equal(RedisMutationStatus.Refused, result.Status);
        Assert.Equal("key must not be blank", result.Message);
        Assert.Empty(harness.Runner.Sets);
    }

    [Fact]
    public async Task Set_Refuses_Key_Over_1024_Bytes()
    {
        var harness = NewHarness();

        var result = await harness.Service.SetAsync(
            harness.Connection, Database0(), new string('k', 1025), "v", null, "debug");

        Assert.Equal(RedisMutationStatus.Refused, result.Status);
        Assert.Contains("1024", result.Message);
        Assert.Empty(harness.Runner.Sets);
    }

    [Fact]
    public async Task Set_Refuses_Value_Over_64KB()
    {
        var harness = NewHarness();

        var result = await harness.Service.SetAsync(
            harness.Connection, Database0(), "k", new string('v', 64 * 1024 + 1), null, "debug");

        Assert.Equal(RedisMutationStatus.Refused, result.Status);
        Assert.Contains("65536", result.Message);
        Assert.Empty(harness.Runner.Sets);
    }

    [Fact]
    public async Task Set_Refuses_Ttl_Below_One()
    {
        var harness = NewHarness();

        var result = await harness.Service.SetAsync(
            harness.Connection, Database0(), "k", "v", 0, "debug");

        Assert.Equal(RedisMutationStatus.Refused, result.Status);
        Assert.Equal("ttlSeconds must be at least 1", result.Message);
        Assert.Empty(harness.Runner.Sets);
    }

    // --- connection eligibility ----------------------------------------------

    [Fact]
    public async Task Set_Refuses_ReadOnly_Connection()
    {
        var harness = NewHarness(Connection(readOnly: true));

        var result = await harness.Service.SetAsync(
            harness.Connection, Database0(), "k", "v", null, "debug");

        Assert.Equal(RedisMutationStatus.Refused, result.Status);
        Assert.Equal("mutations are not allowed on a read-only connection", result.Message);
        Assert.Empty(harness.Runner.Sets);
        Assert.Empty(harness.Gate.Requests);
    }

    [Fact]
    public async Task Set_Refuses_When_Set_Flag_Off()
    {
        // The other two flags on do not help: each operation needs its own.
        var harness = NewHarness(Connection(allowSet: false, allowExpire: true, allowDelete: true));

        var result = await harness.Service.SetAsync(
            harness.Connection, Database0(), "k", "v", null, "debug");

        Assert.Equal(RedisMutationStatus.Refused, result.Status);
        Assert.Equal(
            "redis set is not allowed on connection 'c1': enable the set permission for this connection",
            result.Message);
        Assert.Empty(harness.Runner.Sets);
        Assert.Empty(harness.Gate.Requests);
    }

    [Fact]
    public async Task Set_Refuses_NonString_Existing_Key()
    {
        var harness = NewHarness();
        harness.Runner.Type = RedisType.Hash;

        var result = await harness.Service.SetAsync(
            harness.Connection, Database0(), "k", "v", null, "debug");

        Assert.Equal(RedisMutationStatus.Refused, result.Status);
        Assert.Contains("hash", result.Message);
        Assert.Empty(harness.Runner.Sets);
        Assert.Empty(harness.Gate.Requests);
    }

    // --- the write ------------------------------------------------------------

    [Fact]
    public async Task Set_Writes_Value_With_Ttl()
    {
        var harness = NewHarness();

        var result = await harness.Service.SetAsync(
            harness.Connection, Database0(), "k", "v", 60, "debug a stale key");

        var call = Assert.Single(harness.Runner.Sets);
        Assert.Equal(new SetCall("k", "v", 60), call);
        Assert.Equal(RedisMutationStatus.Executed, result.Status);
        Assert.True(result.Applied);
        Assert.Equal("manual", result.Approval);
        Assert.Equal(["k"], harness.Cache.RemovedKeys);
    }

    [Fact]
    public async Task Set_Without_Ttl_Writes_Plain_Set()
    {
        var harness = NewHarness();

        var result = await harness.Service.SetAsync(
            harness.Connection, Database0(), "k", "v", null, "debug a stale key");

        var call = Assert.Single(harness.Runner.Sets);
        Assert.Equal("k", call.Key);
        Assert.Equal("v", call.Value);
        Assert.Null(call.TtlSeconds);
        Assert.Equal(RedisMutationStatus.Executed, result.Status);
    }

    // --- the gate -------------------------------------------------------------

    [Fact]
    public async Task Set_Denied_Never_Writes()
    {
        var harness = NewHarness();
        harness.Gate.Outcome = new RedisApprovalOutcome(Approved: false, Auto: false, Expired: false);

        var result = await harness.Service.SetAsync(
            harness.Connection, Database0(), "k", "v", null, "debug");

        Assert.Equal(RedisMutationStatus.Denied, result.Status);
        Assert.Empty(harness.Runner.Sets);
        Assert.Empty(harness.Cache.RemovedKeys);
    }

    [Fact]
    public async Task Set_Expired_Returns_Expired()
    {
        var harness = NewHarness();
        harness.Gate.Outcome = new RedisApprovalOutcome(Approved: false, Auto: false, Expired: true);

        var result = await harness.Service.SetAsync(
            harness.Connection, Database0(), "k", "v", null, "debug");

        Assert.Equal(RedisMutationStatus.Expired, result.Status);
        Assert.Empty(harness.Runner.Sets);
    }

    [Fact]
    public async Task Set_Auto_Approval_Is_Reported_As_Auto()
    {
        var harness = NewHarness();
        harness.Gate.Outcome = new RedisApprovalOutcome(Approved: true, Auto: true, Expired: false);

        var result = await harness.Service.SetAsync(
            harness.Connection, Database0(), "k", "v", null, "debug");

        Assert.Equal(RedisMutationStatus.Executed, result.Status);
        Assert.Equal("auto", result.Approval);
    }

    [Fact]
    public async Task Set_Flag_Turned_Off_During_Approval_Refuses_And_Never_Writes()
    {
        var harness = NewHarness(
            connection: Connection(allowSet: true),
            onReRead: Connection(allowSet: false));

        var result = await harness.Service.SetAsync(
            harness.Connection, Database0(), "k", "v", null, "debug");

        Assert.Equal(RedisMutationStatus.Refused, result.Status);
        Assert.Empty(harness.Runner.Sets);
    }

    // --- outcome classification ----------------------------------------------

    [Fact]
    public async Task Set_Timeout_After_Send_Returns_Unknown()
    {
        var harness = NewHarness();
        harness.Runner.SetError = new RedisTimeoutException(CommandFlags.None, "timeout", CommandStatus.Sent);

        var result = await harness.Service.SetAsync(
            harness.Connection, Database0(), "k", "v", null, "debug");

        Assert.Equal(RedisMutationStatus.Unknown, result.Status);
        Assert.Contains("redis_inspect", result.Message);
        // The call was made, which is exactly why the outcome is unknown.
        Assert.Single(harness.Runner.Sets);
        // A landed write must not be hidden by a stale cached inspection.
        Assert.Equal(["k"], harness.Cache.RemovedKeys);
    }

    [Fact]
    public async Task Set_Connection_Failure_Returns_Failed()
    {
        var harness = NewHarness();
        harness.Runner.SetError = new RedisConnectionException(
            ConnectionFailureType.UnableToConnect,
            CommandFlags.None,
            "no connection",
            new Exception("connection refused"),
            CommandStatus.Unknown);

        var result = await harness.Service.SetAsync(
            harness.Connection, Database0(), "k", "v", null, "debug");

        Assert.Equal(RedisMutationStatus.Failed, result.Status);
    }

    [Fact]
    public async Task Set_Connection_Breaks_After_Send_Returns_Unknown()
    {
        var harness = NewHarness();
        // A socket failure can happen after the command was written: the
        // reply is lost, so the service must not claim nothing ran.
        harness.Runner.SetError = new RedisConnectionException(
            ConnectionFailureType.SocketFailure,
            CommandFlags.None,
            "socket broke",
            new Exception("reset"),
            CommandStatus.Unknown);

        var result = await harness.Service.SetAsync(
            harness.Connection, Database0(), "k", "v", null, "debug");

        Assert.Equal(RedisMutationStatus.Unknown, result.Status);
        Assert.Contains("redis_inspect", result.Message);
        // The write may have landed: the cached inspection is evicted.
        Assert.Equal(["k"], harness.Cache.RemovedKeys);
    }

    // --- audit ----------------------------------------------------------------

    [Fact]
    public async Task Set_Writes_One_Audit_Entry_With_Key_But_No_Value()
    {
        var harness = NewHarness();

        var result = await harness.Service.SetAsync(
            harness.Connection, Database0(), "user:1:token", "super-secret-value", null, "rotate");

        Assert.Equal(RedisMutationStatus.Executed, result.Status);
        var entry = Assert.Single(harness.Audit.Entries);
        Assert.Equal(DatabaseAuditActions.RedisSet, entry.Action);
        Assert.Equal(AuditCategory.Database, entry.Category);
        Assert.NotNull(entry.Query);
        Assert.Contains("user:1:token", entry.Query);
        Assert.DoesNotContain("super-secret-value", entry.Query);
        Assert.Null(entry.Metadata?.Content);
    }

    // --- the post-approval re-read is what runs ------------------------------

    [Fact]
    public async Task Set_After_Approval_Uses_The_ReRead_Connection()
    {
        var harness = NewHarness(
            connection: Connection(allowSet: true),
            onReRead: Connection(allowSet: true) with { Name = "fresh" });

        await harness.Service.SetAsync(harness.Connection, Database0(), "k", "v", null, "debug");

        Assert.Equal("fresh", Assert.Single(harness.Runner.Seen).Name);
    }

    [Fact]
    public async Task Expire_After_Approval_Uses_The_ReRead_Connection()
    {
        var harness = NewHarness(
            connection: Connection(allowExpire: true),
            onReRead: Connection(allowExpire: true) with { Name = "fresh" });

        await harness.Service.ExpireAsync(harness.Connection, Database0(), "k", 60, persist: false, "debug");

        Assert.Equal("fresh", Assert.Single(harness.Runner.Seen).Name);
    }

    // --- redis_expire ---------------------------------------------------------

    [Fact]
    public async Task Expire_Refuses_When_Neither_Ttl_Nor_Persist()
    {
        var harness = NewExpireHarness();

        var result = await harness.Service.ExpireAsync(
            harness.Connection, Database0(), "k", null, persist: false, "trim a stale key");

        Assert.Equal(RedisMutationStatus.Refused, result.Status);
        Assert.Equal("give exactly one of ttlSeconds or persist", result.Message);
        Assert.Empty(harness.Runner.Expires);
        Assert.Empty(harness.Runner.Persists);
        Assert.Empty(harness.Gate.Requests);
    }

    [Fact]
    public async Task Expire_Refuses_When_Both_Ttl_And_Persist()
    {
        var harness = NewExpireHarness();

        var result = await harness.Service.ExpireAsync(
            harness.Connection, Database0(), "k", 60, persist: true, "trim a stale key");

        Assert.Equal(RedisMutationStatus.Refused, result.Status);
        Assert.Equal("give exactly one of ttlSeconds or persist", result.Message);
        Assert.Empty(harness.Runner.Expires);
        Assert.Empty(harness.Runner.Persists);
        Assert.Empty(harness.Gate.Requests);
    }

    [Fact]
    public async Task Expire_Uses_Expire_Command_When_Ttl_Given()
    {
        var harness = NewExpireHarness();

        var result = await harness.Service.ExpireAsync(
            harness.Connection, Database0(), "k", 60, persist: false, "trim a stale key");

        Assert.Equal(new ExpireCall("k", 60), Assert.Single(harness.Runner.Expires));
        Assert.Empty(harness.Runner.Persists);
        Assert.Equal(RedisMutationStatus.Executed, result.Status);
        Assert.True(result.Applied);
        Assert.Equal("manual", result.Approval);
        var request = Assert.Single(harness.Gate.Requests);
        Assert.Equal(RedisApprovalOperations.Expire, request.Operation);
        Assert.Equal(60, request.TtlSeconds);
        Assert.False(request.Persist);
    }

    [Fact]
    public async Task Expire_Uses_Persist_Command_When_Persist()
    {
        var harness = NewExpireHarness();

        var result = await harness.Service.ExpireAsync(
            harness.Connection, Database0(), "k", null, persist: true, "keep the key forever");

        Assert.Equal("k", Assert.Single(harness.Runner.Persists));
        Assert.Empty(harness.Runner.Expires);
        Assert.Equal(RedisMutationStatus.Executed, result.Status);
        Assert.True(result.Applied);
        var request = Assert.Single(harness.Gate.Requests);
        Assert.Equal(RedisApprovalOperations.Expire, request.Operation);
        Assert.Null(request.TtlSeconds);
        Assert.True(request.Persist);
    }

    [Fact]
    public async Task Expire_On_Missing_Key_Returns_Executed_Not_Applied()
    {
        var harness = NewExpireHarness();
        harness.Runner.ExpireResult = false;

        var result = await harness.Service.ExpireAsync(
            harness.Connection, Database0(), "k", 60, persist: false, "trim a stale key");

        Assert.Equal(RedisMutationStatus.Executed, result.Status);
        Assert.False(result.Applied);
    }

    [Fact]
    public async Task Expire_Refuses_When_Expire_Flag_Off()
    {
        var harness = NewHarness();

        var result = await harness.Service.ExpireAsync(
            harness.Connection, Database0(), "k", 60, persist: false, "trim a stale key");

        Assert.Equal(RedisMutationStatus.Refused, result.Status);
        Assert.Equal(
            "redis expire is not allowed on connection 'c1': enable the expire permission for this connection",
            result.Message);
        Assert.Empty(harness.Runner.Expires);
        Assert.Empty(harness.Gate.Requests);
    }

    [Fact]
    public async Task Expire_Denied_Never_Expires()
    {
        var harness = NewExpireHarness();
        harness.Gate.Outcome = new RedisApprovalOutcome(Approved: false, Auto: false, Expired: false);

        var result = await harness.Service.ExpireAsync(
            harness.Connection, Database0(), "k", 60, persist: false, "trim a stale key");

        Assert.Equal(RedisMutationStatus.Denied, result.Status);
        Assert.Empty(harness.Runner.Expires);
        Assert.Empty(harness.Runner.Persists);
        Assert.Empty(harness.Cache.RemovedKeys);
        Assert.Equal(AuditOutcome.Denied, Assert.Single(harness.Audit.Entries).Outcome);
    }

    [Fact]
    public async Task Expire_Expired_Returns_Expired()
    {
        var harness = NewExpireHarness();
        harness.Gate.Outcome = new RedisApprovalOutcome(Approved: false, Auto: false, Expired: true);

        var result = await harness.Service.ExpireAsync(
            harness.Connection, Database0(), "k", 60, persist: false, "trim a stale key");

        Assert.Equal(RedisMutationStatus.Expired, result.Status);
        Assert.Empty(harness.Runner.Expires);
    }

    [Fact]
    public async Task Expire_Evicts_Cached_Key()
    {
        var harness = NewExpireHarness();

        var result = await harness.Service.ExpireAsync(
            harness.Connection, Database0(), "k", 60, persist: false, "trim a stale key");

        Assert.Equal(RedisMutationStatus.Executed, result.Status);
        Assert.Equal(["k"], harness.Cache.RemovedKeys);
        Assert.Equal(DatabaseAuditActions.RedisExpire, Assert.Single(harness.Audit.Entries).Action);
    }

    [Fact]
    public async Task Expire_Timeout_After_Send_Returns_Unknown()
    {
        var harness = NewExpireHarness();
        harness.Runner.ExpireError = new RedisTimeoutException(CommandFlags.None, "timeout", CommandStatus.Sent);

        var result = await harness.Service.ExpireAsync(
            harness.Connection, Database0(), "k", 60, persist: false, "trim a stale key");

        Assert.Equal(RedisMutationStatus.Unknown, result.Status);
        Assert.Contains("redis_inspect", result.Message);
        // The call was made, which is exactly why the outcome is unknown.
        Assert.Single(harness.Runner.Expires);
        // A landed command must not be hidden by a stale cached inspection.
        Assert.Equal(["k"], harness.Cache.RemovedKeys);
    }

    [Fact]
    public async Task Expire_Cluster_Deployment_Is_Refused_Before_The_Gate()
    {
        // The deployment refusal must land before a person is asked: a card
        // for a command that can never run is noise, and the type probe is
        // what surfaces it (the runner refuses cluster/sentinel there).
        var harness = NewExpireHarness();
        harness.Runner.TypeError = new NotSupportedException(RedisRequirement.StandaloneOnly);

        var result = await harness.Service.ExpireAsync(
            harness.Connection, Database0(), "k", 60, persist: false, "trim a stale key");

        Assert.Equal(RedisMutationStatus.Refused, result.Status);
        Assert.Equal(RedisRequirement.StandaloneOnly, result.Message);
        Assert.Empty(harness.Gate.Requests);
        Assert.Empty(harness.Runner.Expires);
        // The refusal is a recorded attempt, not an escaping exception.
        Assert.Single(harness.Audit.Entries);
    }

    [Fact]
    public async Task Expire_Cluster_Deployment_Returns_Refused()
    {
        var harness = NewExpireHarness();
        harness.Runner.ExpireError = new NotSupportedException(RedisRequirement.StandaloneOnly);

        var result = await harness.Service.ExpireAsync(
            harness.Connection, Database0(), "k", 60, persist: false, "trim a stale key");

        Assert.Equal(RedisMutationStatus.Refused, result.Status);
        Assert.Equal(RedisRequirement.StandaloneOnly, result.Message);
        // The refusal is a recorded attempt, not an escaping exception.
        Assert.Single(harness.Audit.Entries);
    }

    // --- redis_delete ---------------------------------------------------------

    [Fact]
    public async Task Delete_Missing_Key_Skips_Approval()
    {
        var harness = NewDeleteHarness();
        harness.Runner.Type = RedisType.None;

        var result = await harness.Service.DeleteAsync(
            harness.Connection, Database0(), "k", "drop a stale key");

        Assert.Equal(RedisMutationStatus.Executed, result.Status);
        Assert.False(result.Applied);
        Assert.Null(result.Approval);
        // Nothing is asked when there is nothing to delete...
        Assert.Empty(harness.Gate.Requests);
        Assert.Empty(harness.Runner.Deletes);
        // ...and the TTL, only meaningful for an existing key, is not read.
        Assert.Empty(harness.Runner.TtlReads);
        Assert.Empty(harness.Read.Inspected);
    }

    [Fact]
    public async Task Delete_Existing_Key_Asks_Then_Deletes()
    {
        var harness = NewDeleteHarness();
        harness.Runner.Type = RedisType.String;
        harness.Runner.Ttl = 60;
        harness.Read.NextInspection = Inspection("string", "hello");

        var result = await harness.Service.DeleteAsync(
            harness.Connection, Database0(), "k", "drop a stale key");

        Assert.Equal("k", Assert.Single(harness.Runner.Deletes));
        Assert.Equal(RedisMutationStatus.Executed, result.Status);
        Assert.True(result.Applied);
        Assert.Equal("manual", result.Approval);
        var request = Assert.Single(harness.Gate.Requests);
        Assert.Equal(RedisApprovalOperations.Delete, request.Operation);
        Assert.Equal("k", request.Key);
        Assert.Equal(60, request.TtlSeconds);
        Assert.Contains("type: string", request.ValuePreview);
        Assert.Contains("ttl: 60s", request.ValuePreview);
        Assert.Contains("hello", request.ValuePreview);
    }

    [Fact]
    public async Task Delete_Key_Vanished_After_Approval_Returns_Not_Applied()
    {
        var harness = NewDeleteHarness();
        harness.Runner.Type = RedisType.String;
        harness.Runner.DeleteResult = false;

        var result = await harness.Service.DeleteAsync(
            harness.Connection, Database0(), "k", "drop a stale key");

        Assert.Equal(RedisMutationStatus.Executed, result.Status);
        Assert.False(result.Applied);
    }

    [Fact]
    public async Task Delete_Needs_Delete_Flag_Even_When_Grant_Active()
    {
        // set and expire are allowed and a grant would approve anything, but
        // each operation needs its own flag: a grant cannot widen it.
        var harness = NewHarness(Connection(allowSet: true, allowExpire: true, allowDelete: false));
        harness.Gate.Outcome = new RedisApprovalOutcome(Approved: true, Auto: true, Expired: false);

        var result = await harness.Service.DeleteAsync(
            harness.Connection, Database0(), "k", "drop a stale key");

        Assert.Equal(RedisMutationStatus.Refused, result.Status);
        Assert.Equal(
            "redis delete is not allowed on connection 'c1': enable the delete permission for this connection",
            result.Message);
        Assert.Empty(harness.Gate.Requests);
        Assert.Empty(harness.Runner.Deletes);
    }

    [Fact]
    public async Task Delete_Card_Carries_Type_Ttl_And_Capped_Preview()
    {
        var harness = NewDeleteHarness();
        harness.Runner.Type = RedisType.String;
        // -1 after a non-None type probe means "no expiry", not "missing".
        harness.Runner.Ttl = -1;
        // Four bytes per character: far over the 1 KB preview cap, and a cut
        // between the halves of a pair would leave a lone surrogate.
        harness.Read.NextInspection = Inspection("string", string.Concat(Enumerable.Repeat("😀", 600)));

        await harness.Service.DeleteAsync(harness.Connection, Database0(), "k", "drop a stale key");

        var request = Assert.Single(harness.Gate.Requests);
        Assert.Contains("type: string", request.ValuePreview);
        Assert.Contains("no expiry", request.ValuePreview);
        Assert.Null(request.TtlSeconds);
        Assert.NotNull(request.ValuePreview);
        Assert.True(System.Text.Encoding.UTF8.GetByteCount(request.ValuePreview!) <= 1024);
        Assert.EndsWith("…", request.ValuePreview);
        Assert.False(char.IsHighSurrogate(request.ValuePreview![^2]));
    }

    [Fact]
    public async Task Delete_Denied_Never_Deletes()
    {
        var harness = NewDeleteHarness();
        harness.Runner.Type = RedisType.String;
        harness.Gate.Outcome = new RedisApprovalOutcome(Approved: false, Auto: false, Expired: false);

        var result = await harness.Service.DeleteAsync(
            harness.Connection, Database0(), "k", "drop a stale key");

        Assert.Equal(RedisMutationStatus.Denied, result.Status);
        Assert.Empty(harness.Runner.Deletes);
        Assert.Empty(harness.Cache.RemovedKeys);
    }

    [Fact]
    public async Task Delete_Expired_Returns_Expired()
    {
        var harness = NewDeleteHarness();
        harness.Runner.Type = RedisType.String;
        harness.Gate.Outcome = new RedisApprovalOutcome(Approved: false, Auto: false, Expired: true);

        var result = await harness.Service.DeleteAsync(
            harness.Connection, Database0(), "k", "drop a stale key");

        Assert.Equal(RedisMutationStatus.Expired, result.Status);
        Assert.Empty(harness.Runner.Deletes);
    }

    [Fact]
    public async Task Delete_Evicts_Cached_Key()
    {
        var harness = NewDeleteHarness();
        harness.Runner.Type = RedisType.Hash;

        var result = await harness.Service.DeleteAsync(
            harness.Connection, Database0(), "k", "drop a stale key");

        Assert.Equal(RedisMutationStatus.Executed, result.Status);
        Assert.Equal(["k"], harness.Cache.RemovedKeys);
        Assert.Equal(DatabaseAuditActions.RedisDelete, Assert.Single(harness.Audit.Entries).Action);
    }

    [Fact]
    public async Task Delete_Cluster_Deployment_Returns_Refused()
    {
        var harness = NewDeleteHarness();
        harness.Runner.Type = RedisType.String;
        harness.Runner.DeleteError = new NotSupportedException(RedisRequirement.StandaloneOnly);

        var result = await harness.Service.DeleteAsync(
            harness.Connection, Database0(), "k", "drop a stale key");

        Assert.Equal(RedisMutationStatus.Refused, result.Status);
        Assert.Equal(RedisRequirement.StandaloneOnly, result.Message);
        // The refusal is a recorded attempt, not an escaping exception.
        Assert.Single(harness.Audit.Entries);
    }

    [Fact]
    public async Task Delete_Key_Gone_Before_Approval_Skips_It()
    {
        var harness = NewDeleteHarness();
        harness.Runner.Type = RedisType.String;
        // The read service throws when the key disappears between the probe
        // and the inspection that builds the card.
        harness.Read.InspectError = new KeyNotFoundException("key not found");

        var result = await harness.Service.DeleteAsync(
            harness.Connection, Database0(), "k", "drop a stale key");

        Assert.Equal(RedisMutationStatus.Executed, result.Status);
        Assert.False(result.Applied);
        Assert.Empty(harness.Gate.Requests);
        Assert.Empty(harness.Runner.Deletes);
    }

    [Fact]
    public async Task Delete_After_Approval_Uses_The_ReRead_Connection()
    {
        var harness = NewHarness(
            connection: Connection(allowDelete: true),
            onReRead: Connection(allowDelete: true) with { Name = "fresh" });
        harness.Runner.Type = RedisType.String;

        await harness.Service.DeleteAsync(harness.Connection, Database0(), "k", "drop a stale key");

        // The DEL is the last command; it must carry the post-approval row.
        Assert.Equal("fresh", harness.Runner.Seen[^1].Name);
    }

    // --- doubles --------------------------------------------------------------

    private sealed record SetCall(
        string Key,
        string Value,
        int? TtlSeconds);

    private sealed record ExpireCall(
        string Key,
        int TtlSeconds);

    private sealed record Harness(
        RedisKeyMutationService Service,
        DatabaseConnection Connection,
        FakeRunner Runner,
        FakeGate Gate,
        FakeCache Cache,
        FakeStore Store,
        FakeRead Read,
        FakeAudit Audit);

    /// <summary>Records every write and lets a test make the write throw after it was recorded.</summary>
    private sealed class FakeRunner : IRedisCommandRunner
    {
        public List<SetCall> Sets { get; } = [];

        public List<ExpireCall> Expires { get; } = [];

        public List<string> Persists { get; } = [];

        public List<string> Deletes { get; } = [];

        public List<string> TtlReads { get; } = [];

        /// <summary>The connection each command was called with, in order.</summary>
        public List<DatabaseConnection> Seen { get; } = [];

        public RedisType Type { get; set; } = RedisType.None;

        public long Ttl { get; set; } = -1;

        public Exception? SetError { get; set; }

        public Exception? ExpireError { get; set; }

        public Exception? DeleteError { get; set; }

        public Exception? TypeError { get; set; }

        public bool ExpireResult { get; set; } = true;

        public bool PersistResult { get; set; } = true;

        public bool DeleteResult { get; set; } = true;

        public Task SetAsync(
            DatabaseConnection connection,
            RedisDatabaseIndex database,
            string key,
            string value,
            int? ttlSeconds,
            CancellationToken ct = default)
        {
            // Recorded before the failure is raised: a throwing write is one
            // that was sent, which is what makes its outcome unknown.
            Seen.Add(connection);
            Sets.Add(new SetCall(key, value, ttlSeconds));
            return SetError is null ? Task.CompletedTask : Task.FromException(SetError);
        }

        public Task<bool> ExpireAsync(
            DatabaseConnection connection,
            RedisDatabaseIndex database,
            string key,
            int ttlSeconds,
            CancellationToken ct = default)
        {
            Seen.Add(connection);
            Expires.Add(new ExpireCall(key, ttlSeconds));
            return ExpireError is null ? Task.FromResult(ExpireResult) : Task.FromException<bool>(ExpireError);
        }

        public Task<bool> PersistAsync(
            DatabaseConnection connection,
            RedisDatabaseIndex database,
            string key,
            CancellationToken ct = default)
        {
            Seen.Add(connection);
            Persists.Add(key);
            return Task.FromResult(PersistResult);
        }

        public Task<bool> DeleteAsync(DatabaseConnection connection, RedisDatabaseIndex database, string key, CancellationToken ct = default)
        {
            Seen.Add(connection);
            Deletes.Add(key);
            return DeleteError is null ? Task.FromResult(DeleteResult) : Task.FromException<bool>(DeleteError);
        }

        public Task<RedisType> TypeAsync(DatabaseConnection connection, RedisDatabaseIndex database, string key, CancellationToken ct = default) =>
            TypeError is null ? Task.FromResult(Type) : Task.FromException<RedisType>(TypeError);

        public Task<long> TtlSecondsAsync(DatabaseConnection connection, RedisDatabaseIndex database, string key, CancellationToken ct = default)
        {
            TtlReads.Add(key);
            return Task.FromResult(Ttl);
        }

        private static Task<T> Unused<T>() =>
            throw new NotSupportedException("not part of the tested redis pipeline.");
    }

    private sealed class FakeGate : IRedisApprovalGate
    {
        public List<RedisApprovalRequest> Requests { get; } = [];

        public RedisApprovalOutcome Outcome { get; set; } = new(Approved: true, Auto: false, Expired: false);

        public Task<RedisApprovalOutcome> RequestAsync(RedisApprovalRequest request, CancellationToken ct = default)
        {
            Requests.Add(request);
            return Task.FromResult(Outcome);
        }
    }

    private sealed class FakeCache : IRedisReadCache
    {
        public List<string> RemovedKeys { get; } = [];

        public bool TryGetDatabases(string connectionId, out IReadOnlyList<RedisDatabaseInfo>? value, out DateTimeOffset? cachedAt)
        {
            value = null;
            cachedAt = null;
            return false;
        }

        public void SetDatabases(string connectionId, IReadOnlyList<RedisDatabaseInfo> value)
        {
        }

        public bool TryGetKey(string connectionId, RedisDatabaseIndex database, string key, out KeyInspectResult? value, out DateTimeOffset? cachedAt)
        {
            value = null;
            cachedAt = null;
            return false;
        }

        public void SetKey(string connectionId, RedisDatabaseIndex database, KeyInspectResult value)
        {
        }

        public void RemoveKey(string connectionId, RedisDatabaseIndex database, string key) =>
            RemovedKeys.Add(key);

        public bool TryGetPage(string connectionId, RedisDatabaseIndex database, string prefix, long cursor, int pageOffset, int pageSize, out KeyPage? value, out DateTimeOffset? cachedAt)
        {
            value = null;
            cachedAt = null;
            return false;
        }

        public KeyPage SetPage(string connectionId, RedisDatabaseIndex database, string prefix, long cursor, int pageOffset, int pageSize, KeyPage value) =>
            value;

        public void InvalidateConnection(string connectionId)
        {
        }
    }

    /// <summary>Answers inspections (the delete card's preview) and refuses the rest of the read surface.</summary>
    private sealed class FakeRead : IRedisKeyReadService
    {
        public List<string> Inspected { get; } = [];

        public KeyInspectResult NextInspection { get; set; } = Inspection("string", "v");

        public Exception? InspectError { get; set; }

        public Task<KeyInspectResult> InspectAsync(
            DatabaseConnection connection,
            RedisDatabaseIndex database,
            string key,
            CancellationToken cancellationToken = default,
            bool preferCache = true)
        {
            Inspected.Add(key);
            return InspectError is null
                ? Task.FromResult(NextInspection)
                : Task.FromException<KeyInspectResult>(InspectError);
        }

        public Task<KeyPage> ScanAsync(DatabaseConnection connection, RedisDatabaseIndex database, string prefix, long cursor, int pageOffset, int pageSize, CancellationToken cancellationToken = default, bool preferCache = true) =>
            Unused<KeyPage>();

        public Task<RedisKeyProbeResult> ProbeKeyAsync(DatabaseConnection connection, RedisDatabaseIndex database, string key, CancellationToken cancellationToken = default) =>
            Unused<RedisKeyProbeResult>();

        public Task<IReadOnlyList<RedisKeyProbeResult>> ProbeKeysAsync(DatabaseConnection connection, RedisDatabaseIndex database, IReadOnlyList<string> keys, CancellationToken cancellationToken = default) =>
            Unused<IReadOnlyList<RedisKeyProbeResult>>();

        public Task<RedisCommandResult> ExecuteCommandAsync(DatabaseConnection connection, RedisDatabaseIndex database, string command, IReadOnlyList<string> args, CancellationToken cancellationToken = default) =>
            Unused<RedisCommandResult>();

        public Task<IReadOnlyList<RedisDatabaseInfo>> ListDatabasesAsync(DatabaseConnection connection, CancellationToken cancellationToken = default, bool preferCache = true) =>
            Unused<IReadOnlyList<RedisDatabaseInfo>>();

        public Task<RedisKeyDeleteResult> DeleteKeyAsync(DatabaseConnection connection, RedisDatabaseIndex database, string key, CancellationToken ct = default) =>
            Unused<RedisKeyDeleteResult>();

        public Task<RedisPrefixPreviewResult> PreviewPrefixAsync(DatabaseConnection connection, RedisDatabaseIndex database, string prefix, CancellationToken ct = default) =>
            Unused<RedisPrefixPreviewResult>();

        public Task<RedisPrefixDeleteResult> DeletePrefixAsync(DatabaseConnection connection, RedisDatabaseIndex database, string prefix, CancellationToken ct = default) =>
            Unused<RedisPrefixDeleteResult>();

        private static Task<T> Unused<T>() =>
            throw new NotSupportedException("not part of the tested redis pipeline.");
    }

    /// <summary>Always answers with one row, so a re-read can differ from the request's snapshot.</summary>
    private sealed class FakeStore(DatabaseConnection found) : IDatabaseConnectionStore
    {
        public Task<DatabaseConnection?> FindAsync(string id, CancellationToken ct = default) =>
            Task.FromResult<DatabaseConnection?>(found);

        public Task<IReadOnlyList<DatabaseConnection>> ListAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<DatabaseConnection>>([]);

        public Task UpsertAsync(DatabaseConnection connection, CancellationToken ct = default) =>
            Task.CompletedTask;

        public Task<bool> RemoveAsync(string id, CancellationToken ct = default) =>
            Task.FromResult(false);

        public Task MarkConnectedAsync(string id, DateTimeOffset at, CancellationToken ct = default) =>
            Task.CompletedTask;
    }

    private sealed class FakeAudit : IAuditLogger
    {
        public List<AuditEvent> Entries { get; } = [];

        public ValueTask RecordAsync(AuditEvent entry, CancellationToken ct = default)
        {
            Entries.Add(entry);
            return ValueTask.CompletedTask;
        }
    }
}
