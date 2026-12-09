using Eling.Backend.Mcp.Tools;
using Eling.Core.Database;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Eling.Backend.Tests.Mcp;

/// <summary>
/// The three Redis mutation MCP tools. They are thin on purpose: resolve the
/// connection, refuse a non-Redis one, validate the database index, and hand
/// the parsed arguments to <see cref="IRedisKeyMutationService"/> - the
/// service owns the key/value guards, the per-operation permission, the
/// approval, the command, the cache eviction and the audit.
/// </summary>
public sealed class RedisMutationToolsTests
{
    [Fact]
    public async Task Set_Unknown_Connection_Throws_NotFound()
    {
        var service = new FakeMutationService();
        var tool = new RedisSetTool(new FakeStore(null), service, NullLogger<RedisSetTool>.Instance);

        var error = await Assert.ThrowsAsync<KeyNotFoundException>(() =>
            tool.SetAsync("missing", "k", "v", "debug a stale key"));

        Assert.Equal("connection not found", error.Message);
        Assert.Empty(service.Sets);
    }

    [Fact]
    public async Task Set_NonRedis_Connection_Throws_Policy()
    {
        var connection = Connection(DatabaseProvider.Sqlite);
        var service = new FakeMutationService();
        var tool = new RedisSetTool(new FakeStore(connection), service, NullLogger<RedisSetTool>.Instance);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            tool.SetAsync(connection.Id, "k", "v", "debug a stale key"));

        Assert.Equal(RedisRequirement.NotRedis(connection, "key mutation"), error.Message);
        Assert.Empty(service.Sets);
    }

    [Fact]
    public async Task Set_Bad_Database_Index_Throws()
    {
        var connection = Connection();
        var service = new FakeMutationService();
        var tool = new RedisSetTool(new FakeStore(connection), service, NullLogger<RedisSetTool>.Instance);

        var error = await Assert.ThrowsAsync<ArgumentException>(() =>
            tool.SetAsync(connection.Id, "k", "v", "debug a stale key", database: 16));

        Assert.Equal(RedisDatabaseIndex.Refusal, error.Message);
        Assert.Empty(service.Sets);
    }

    [Fact]
    public async Task Set_Passes_Parsed_Arguments_To_Service()
    {
        var connection = Connection();
        var service = new FakeMutationService();
        var tool = new RedisSetTool(new FakeStore(connection), service, NullLogger<RedisSetTool>.Instance);

        var result = await tool.SetAsync(
            connection.Id, "user:1:token", "fresh-value", "rotate a leaked token", database: 3, ttlSeconds: 60);

        var call = Assert.Single(service.Sets);
        Assert.Same(connection, call.Connection);
        Assert.Equal(3, call.Database.Value);
        Assert.Equal("user:1:token", call.Key);
        Assert.Equal("fresh-value", call.Value);
        Assert.Equal(60, call.TtlSeconds);
        Assert.Equal("rotate a leaked token", call.Reason);
        Assert.Same(service.Result, result);
    }

    [Fact]
    public async Task Expire_Passes_Ttl_And_Persist()
    {
        var connection = Connection();
        var service = new FakeMutationService();
        var tool = new RedisExpireTool(new FakeStore(connection), service, NullLogger<RedisExpireTool>.Instance);

        await tool.ExpireAsync(connection.Id, "k", "trim a stale key", database: 2, ttlSeconds: 30);
        await tool.ExpireAsync(connection.Id, "k", "keep it forever", persist: true);

        Assert.Equal(2, service.Expires.Count);
        var withTtl = service.Expires[0];
        Assert.Equal(2, withTtl.Database.Value);
        Assert.Equal("k", withTtl.Key);
        Assert.Equal(30, withTtl.TtlSeconds);
        Assert.False(withTtl.Persist);
        Assert.Equal("trim a stale key", withTtl.Reason);
        var persist = service.Expires[1];
        Assert.Null(persist.TtlSeconds);
        Assert.True(persist.Persist);
        Assert.Equal("keep it forever", persist.Reason);
    }

    [Fact]
    public async Task Delete_Passes_Key_And_Reason()
    {
        var connection = Connection();
        var service = new FakeMutationService();
        var tool = new RedisDeleteTool(new FakeStore(connection), service, NullLogger<RedisDeleteTool>.Instance);

        await tool.DeleteAsync(connection.Id, "stale:key", "drop a stale key", database: 1);

        var call = Assert.Single(service.Deletes);
        Assert.Same(connection, call.Connection);
        Assert.Equal(1, call.Database.Value);
        Assert.Equal("stale:key", call.Key);
        Assert.Equal("drop a stale key", call.Reason);
    }

    // --- doubles --------------------------------------------------------------

    private static DatabaseConnection Connection(DatabaseProvider provider = DatabaseProvider.Redis) =>
        new(
            Id: "c1",
            Name: "cache",
            Provider: provider,
            ConnectionString: "localhost:6379",
            Environment: DatabaseEnvironment.Development,
            AllowAgentMutations: false,
            RequireApprovalForMutations: true,
            CreatedAt: DateTimeOffset.UtcNow,
            LastConnectedAt: null,
            AllowRedisSet: true,
            AllowRedisExpire: true,
            AllowRedisDelete: true);

    private sealed record SetCall(
        DatabaseConnection Connection,
        RedisDatabaseIndex Database,
        string Key,
        string Value,
        int? TtlSeconds,
        string Reason);

    private sealed record ExpireCall(
        DatabaseConnection Connection,
        RedisDatabaseIndex Database,
        string Key,
        int? TtlSeconds,
        bool Persist,
        string Reason);

    private sealed record DeleteCall(
        DatabaseConnection Connection,
        RedisDatabaseIndex Database,
        string Key,
        string Reason);

    /// <summary>Records each call and answers with one shared executed result.</summary>
    private sealed class FakeMutationService : IRedisKeyMutationService
    {
        public List<SetCall> Sets { get; } = [];

        public List<ExpireCall> Expires { get; } = [];

        public List<DeleteCall> Deletes { get; } = [];

        public RedisMutationResult Result { get; } = RedisMutationResult.Executed(true, "manual", "done");

        public Task<RedisMutationResult> SetAsync(
            DatabaseConnection connection,
            RedisDatabaseIndex database,
            string key,
            string value,
            int? ttlSeconds,
            string reason,
            CancellationToken ct = default)
        {
            Sets.Add(new SetCall(connection, database, key, value, ttlSeconds, reason));
            return Task.FromResult(Result);
        }

        public Task<RedisMutationResult> ExpireAsync(
            DatabaseConnection connection,
            RedisDatabaseIndex database,
            string key,
            int? ttlSeconds,
            bool persist,
            string reason,
            CancellationToken ct = default)
        {
            Expires.Add(new ExpireCall(connection, database, key, ttlSeconds, persist, reason));
            return Task.FromResult(Result);
        }

        public Task<RedisMutationResult> DeleteAsync(
            DatabaseConnection connection,
            RedisDatabaseIndex database,
            string key,
            string reason,
            CancellationToken ct = default)
        {
            Deletes.Add(new DeleteCall(connection, database, key, reason));
            return Task.FromResult(Result);
        }
    }

    /// <summary>Answers the one lookup the tools make; the rest is out of scope.</summary>
    private sealed class FakeStore(DatabaseConnection? found) : IDatabaseConnectionStore
    {
        public Task<DatabaseConnection?> FindAsync(string id, CancellationToken ct = default) =>
            Task.FromResult(found);

        public Task<IReadOnlyList<DatabaseConnection>> ListAsync(CancellationToken ct = default) =>
            Unused<Task<IReadOnlyList<DatabaseConnection>>>();

        public Task UpsertAsync(DatabaseConnection connection, CancellationToken ct = default) =>
            Unused<Task>();

        public Task<bool> RemoveAsync(string id, CancellationToken ct = default) =>
            Unused<Task<bool>>();

        public Task MarkConnectedAsync(string id, DateTimeOffset at, CancellationToken ct = default) =>
            Unused<Task>();

        private static T Unused<T>() =>
            throw new NotSupportedException("not part of the tested tool surface.");
    }
}
