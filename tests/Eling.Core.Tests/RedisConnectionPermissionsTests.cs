using Eling.Core.Database;

namespace Eling.Core.Tests;

/// <summary>
/// The three per-operation Redis mutation flags on a connection.
///
/// They default to off, the factory carries them, and the JSON registry
/// round-trips them. A registry written before the flags existed reads them
/// as off, so an old file grants nothing.
/// </summary>
public sealed class RedisConnectionPermissionsTests : IDisposable
{
    private readonly string _dir = Path.Combine(
        Path.GetTempPath(), "eling-redis-permission-tests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch (Exception ex) { TestLogs.Log("test cleanup: delete temp dir failed", ex); }
    }

    [Fact]
    public void Create_Defaults_AllThree_To_False()
    {
        var conn = DatabaseConnection.Create(
            "cache",
            DatabaseProvider.Redis,
            "localhost:6379",
            DatabaseEnvironment.Development);

        Assert.False(conn.AllowRedisSet);
        Assert.False(conn.AllowRedisExpire);
        Assert.False(conn.AllowRedisDelete);
    }

    [Fact]
    public void Create_Carries_The_Three_Flags()
    {
        var conn = DatabaseConnection.Create(
            "cache",
            DatabaseProvider.Redis,
            "localhost:6379",
            DatabaseEnvironment.Development,
            allowRedisSet: true,
            allowRedisExpire: false,
            allowRedisDelete: true);

        Assert.True(conn.AllowRedisSet);
        Assert.False(conn.AllowRedisExpire);
        Assert.True(conn.AllowRedisDelete);
    }

    [Fact]
    public async Task JsonStore_RoundTrips_The_Flags_And_Old_Files_Default_To_False()
    {
        var path = Path.Combine(_dir, "databases.json");

        using (var store = new JsonDatabaseConnectionStore(path))
        {
            await store.UpsertAsync(DatabaseConnection.Create(
                "cache",
                DatabaseProvider.Redis,
                "localhost:6379",
                DatabaseEnvironment.Development,
                allowRedisSet: true,
                allowRedisExpire: true,
                allowRedisDelete: false));
        }

        using (var store = new JsonDatabaseConnectionStore(path))
        {
            var read = Assert.Single(await store.ListAsync());
            Assert.True(read.AllowRedisSet);
            Assert.True(read.AllowRedisExpire);
            Assert.False(read.AllowRedisDelete);
        }

        // Written before the flags existed: none of the three fields is in the file.
        await File.WriteAllTextAsync(path, """
            [
              {
                "id": "legacy",
                "name": "old cache",
                "provider": 2,
                "connectionString": "localhost:6379",
                "environment": 0,
                "allowAgentMutations": true,
                "requireApprovalForMutations": true,
                "createdAt": "2026-01-01T00:00:00+00:00",
                "lastConnectedAt": null
              }
            ]
            """);

        using (var store = new JsonDatabaseConnectionStore(path))
        {
            var read = Assert.Single(await store.ListAsync());
            Assert.Equal("legacy", read.Id);
            Assert.True(read.AllowAgentMutations);
            Assert.False(read.AllowRedisSet);
            Assert.False(read.AllowRedisExpire);
            Assert.False(read.AllowRedisDelete);
        }
    }
}
