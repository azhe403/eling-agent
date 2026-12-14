using System.Text.Json;

using Eling.Core.Database;
using Eling.Core.Serialization;

using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Eling.Core.Tests;

/// <summary>
/// The read path is cache-first: a snapshot on file answers at once, whatever
/// its age, and says so. The real answer is a separate, cache-bypassing read,
/// so a reachable database is never described as anything but live and a
/// snapshot never passes itself off as current.
/// </summary>
public sealed class DatabaseReadServiceCacheTests : IDisposable
{
    private readonly string _dir = Path.Combine(
        Path.GetTempPath(), "eling-read-service-tests", Guid.NewGuid().ToString("N"));

    private DatabaseReadService NewService()
        => new(new JsonDatabaseReadCache(_dir), NullLogger<DatabaseReadService>.Instance);

    /// <summary>A MySQL connection to a refused port: opening it fails fast.</summary>
    private DatabaseConnection BrokenConnection()
        => DatabaseConnection.Create(
            "broken@local",
            DatabaseProvider.MySql,
            "Server=127.0.0.1;Port=1;Database=broken;User Id=u;Password=p;ConnectionTimeout=1",
            DatabaseEnvironment.Development);

    private static DatabaseSchemaInfo Schema(params string[] tables)
        => new([.. tables.Select(t => new TableSchema(t, "table", [], [], []))]);

    /// <summary>Write a schema entry with a chosen age, bypassing the writer.</summary>
    private void SeedSchema(DatabaseConnection connection, DateTimeOffset cachedAt, DatabaseSchemaInfo schema)
    {
        var cache = new JsonDatabaseReadCache(_dir);
        cache.SetSchema(connection.Id, null, schema);

        var path = Path.Combine(_dir, "database-schema-cache.json");
        var file = JsonSerializer.Deserialize<DatabaseSchemaCacheFile>(
            File.ReadAllText(path), JsonDefaults.Shared)!;
        var aged = file with
        {
            Schemas = [.. file.Schemas.Select(s => s with { CachedAt = cachedAt })]
        };
        File.WriteAllText(path, JsonSerializer.Serialize(aged, JsonDefaults.Shared));
    }

    /// <summary>A real SQLite database with one table, and a connection to it.</summary>
    private async Task<DatabaseConnection> HealthyConnectionAsync(string table = "users")
    {
        var db = Path.Combine(_dir, $"healthy-{Guid.NewGuid():N}.db");
        Directory.CreateDirectory(_dir);
        await using (var conn = new SqliteConnection($"Data Source={db}"))
        {
            await conn.OpenAsync();
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = $"CREATE TABLE {table} (id INTEGER PRIMARY KEY, name TEXT);";
            await cmd.ExecuteNonQueryAsync();
        }

        return DatabaseConnection.Create(
            "healthy@local",
            DatabaseProvider.Sqlite,
            $"Data Source={db}",
            DatabaseEnvironment.Development);
    }

    [Fact]
    public async Task ASnapshot_AnswersAsCached_WithoutTouchingTheDatabase()
    {
        // The snapshot answers, whatever its age. The database is not read, so
        // the tables are on screen the moment the cache is - and the answer
        // says it came from the cache, so the caller knows to ask again.
        var connection = BrokenConnection();
        SeedSchema(connection, DateTimeOffset.UtcNow - TimeSpan.FromMinutes(5), Schema("users"));

        var result = await NewService().GetSchemaAsync(connection, null);

        Assert.Equal(CacheSources.Cached, result.Source);
        Assert.True(result.FromCache);
        Assert.Equal("users", Assert.Single(result.Tables).Name);
    }

    [Fact]
    public async Task AnEmptyCache_OnAHealthyDatabase_AnswersAsLive()
    {
        var connection = await HealthyConnectionAsync();

        var result = await NewService().GetSchemaAsync(connection, null);

        Assert.Equal(CacheSources.Live, result.Source);
        Assert.False(result.FromCache);
        Assert.Equal("users", Assert.Single(result.Tables).Name);
    }

    [Fact]
    public async Task AnEmptyCache_OnAnUnreachableDatabase_Throws()
    {
        // There is nothing to answer with: the snapshot is what the cache is
        // for, and there is no snapshot.
        var connection = BrokenConnection();

        var thrown = await Record.ExceptionAsync(() => NewService().GetSchemaAsync(connection, null));

        Assert.IsType<DatabaseUnavailableException>(thrown);
    }

    [Fact]
    public async Task PreferCacheFalse_ReadsTheDatabase_EvenWhenASnapshotExists()
    {
        // The cache-bypassing read is the revalidate: it reaches the database,
        // so a stale snapshot is replaced by the real answer.
        var connection = await HealthyConnectionAsync();
        SeedSchema(connection, DateTimeOffset.UtcNow - TimeSpan.FromMinutes(5), Schema("stale_table"));

        var result = await NewService().GetSchemaAsync(connection, null, preferCache: false);

        Assert.Equal(CacheSources.Live, result.Source);
        Assert.False(result.FromCache);
        // The database was read, so the snapshot's stale table is gone.
        Assert.Equal("users", Assert.Single(result.Tables).Name);
    }

    [Fact]
    public async Task PreferCacheFalse_OnAnUnreachableDatabase_FallsBackToTheSnapshot()
    {
        // A revalidate asks for the database. It cannot be reached, so the
        // snapshot answers - but it says so, and it is not passed off as live.
        var connection = BrokenConnection();
        SeedSchema(connection, DateTimeOffset.UtcNow, Schema("users"));

        var result = await NewService().GetSchemaAsync(connection, null, preferCache: false);

        Assert.Equal(CacheSources.Offline, result.Source);
        Assert.True(result.FromCache);
        Assert.Equal("users", Assert.Single(result.Tables).Name);
    }

    // Note: this used to "DB goes away mid-session", seeding through a live
    // SQLite read. SQLite no longer seeds the snapshot (local reads are
    // live-only by design), so that shape cannot be built without a live
    // server - and it asserted exactly what
    // PreferCacheFalse_OnAnUnreachableDatabase_FallsBackToTheSnapshot does.

    [Fact]
    public async Task OfflineFallback_WarnsOncePerConnectionWithinTheWindow()
    {
        var connection = BrokenConnection();
        SeedSchema(connection, DateTimeOffset.UtcNow, Schema("users"));
        var logger = new LevelCapturingLogger();
        var service = new DatabaseReadService(new JsonDatabaseReadCache(_dir), logger);

        for (var i = 0; i < 3; i++)
        {
            var result = await service.GetSchemaAsync(connection, null, preferCache: false);
            Assert.Equal(CacheSources.Offline, result.Source);
        }

        var warnings = logger.Entries.Where(e =>
            e.Message.StartsWith("Database unavailable; serving cached schema", StringComparison.Ordinal)
            && e.Level == LogLevel.Warning).ToList();
        Assert.Single(warnings);
        Assert.Contains(logger.Entries, e =>
            e.Message.StartsWith("Database unavailable; serving cached schema", StringComparison.Ordinal)
            && e.Level == LogLevel.Debug);
    }

    [Fact]
    public async Task OfflineFallback_WarnsAgainWhenTheWindowHasPassed()
    {
        var connection = BrokenConnection();
        SeedSchema(connection, DateTimeOffset.UtcNow, Schema("users"));
        var time = new ManualClock(DateTimeOffset.UtcNow);
        var logger = new LevelCapturingLogger();
        var service = new DatabaseReadService(new JsonDatabaseReadCache(_dir), logger, time);

        await service.GetSchemaAsync(connection, null, preferCache: false);
        await service.GetSchemaAsync(connection, null, preferCache: false);
        time.Advance(TimeSpan.FromHours(1).Add(TimeSpan.FromSeconds(1)));
        await service.GetSchemaAsync(connection, null, preferCache: false);

        Assert.Equal(2, logger.Entries.Count(e =>
            e.Message.StartsWith("Database unavailable; serving cached schema", StringComparison.Ordinal)
            && e.Level == LogLevel.Warning));
    }

    [Fact]
    public async Task OfflineFallback_TracksTheWindowPerConnection()
    {
        var first = BrokenConnection();
        var second = BrokenConnection();
        SeedSchema(first, DateTimeOffset.UtcNow, Schema("users"));
        SeedSchema(second, DateTimeOffset.UtcNow, Schema("orders"));
        var logger = new LevelCapturingLogger();
        var service = new DatabaseReadService(new JsonDatabaseReadCache(_dir), logger);

        await service.GetSchemaAsync(first, null, preferCache: false);
        await service.GetSchemaAsync(first, null, preferCache: false);
        await service.GetSchemaAsync(second, null, preferCache: false);

        Assert.Equal(2, logger.Entries.Count(e =>
            e.Message.StartsWith("Database unavailable; serving cached schema", StringComparison.Ordinal)
            && e.Level == LogLevel.Warning));
    }

    [Fact]
    public async Task ACachedAnswer_CarriesAConsistentTtl()
    {
        var connection = BrokenConnection();
        var cachedAt = DateTimeOffset.UtcNow - TimeSpan.FromMinutes(5);
        SeedSchema(connection, cachedAt, Schema("users"));

        var result = await NewService().GetSchemaAsync(connection, null);

        Assert.Equal(cachedAt, result.CachedAt);
        Assert.Equal(cachedAt + IDatabaseReadCache.DefaultMaxAge, result.CacheExpiresAt);
        Assert.NotNull(result.CacheTtlSeconds);
        var expected = (long)Math.Max(0, (result.CacheExpiresAt!.Value - DateTimeOffset.UtcNow).TotalSeconds);
        Assert.InRange(result.CacheTtlSeconds!.Value, expected - 5, expected + 5);
    }

    private sealed class LevelCapturingLogger : ILogger<DatabaseReadService>
    {
        private readonly List<(LogLevel Level, string Message)> _entries = [];

        public IReadOnlyList<(LogLevel Level, string Message)> Entries => _entries;

        public IDisposable BeginScope<TState>(TState state) where TState : notnull => Scope.Instance;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
            => _entries.Add((logLevel, formatter(state, exception)));

        private sealed class Scope : IDisposable
        {
            public static readonly Scope Instance = new();
            public void Dispose() { }
        }
    }

    private sealed class ManualClock(DateTimeOffset now) : TimeProvider
    {
        private DateTimeOffset _now = now;

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan by) => _now += by;
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
        }
        catch (IOException ex)
        {
            TestLogs.Log("test cleanup: delete temp dir failed", ex);
        }
    }
}
