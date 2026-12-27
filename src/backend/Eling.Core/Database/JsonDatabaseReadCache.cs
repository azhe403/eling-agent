using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

using Eling.Core.Serialization;
using Microsoft.Extensions.Logging;

namespace Eling.Core.Database;

/// <summary>
/// File-backed implementation of <see cref="IDatabaseReadCache"/>. Schema and
/// query (data) entries are stored in two separate files so a data write never
/// rewrites the (rarely changing) schema file and vice versa.
///
/// <para>
/// Both files share one lock. Forgetting a connection is one operation over
/// one logical cache: with two locks it could finish half-way and leave the
/// query file still holding entries for a connection that no longer exists.
/// The files are small and the lock is held for milliseconds, so one lock
/// costs nothing and removes a whole class of interleavings.
/// </para>
/// </summary>
public sealed class JsonDatabaseReadCache : IDatabaseReadCache, IDisposable
{
    private readonly CacheFileGate _cacheSchemaGate;
    private readonly CacheFileGate _cacheQueryGate;
    private readonly ILogger<JsonDatabaseReadCache>? _logger;

    public JsonDatabaseReadCache(
        string dataDirectory,
        ILogger<JsonDatabaseReadCache>? logger = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataDirectory);
        var dir = Path.GetFullPath(dataDirectory);
        _logger = logger;
        var lockName = CacheFileLock.NameFor(dir, "sql");
        _cacheSchemaGate = new CacheFileGate(
            Path.Combine(dir, "database-schema-cache.json"), lockName, logger);
        _cacheQueryGate = new CacheFileGate(
            Path.Combine(dir, "database-query-cache.json"), lockName, logger);
    }

    public bool TryGetSchema(
        string connectionId,
        string? database,
        out DatabaseSchemaInfo? value,
        out DateTimeOffset? cachedAt)
    {
        value = null;
        cachedAt = null;

        try
        {
            var found = false;
            DatabaseSchemaInfo? v = null;
            DateTimeOffset? ca = null;
            _cacheSchemaGate.WithGate(() =>
            {
                var file = _cacheSchemaGate.Load(() => new DatabaseSchemaCacheFile([], []));
                var entry = file.Schemas.FirstOrDefault(e =>
                    string.Equals(e.ConnectionId, connectionId, StringComparison.Ordinal) &&
                    string.Equals(e.Database, database, StringComparison.Ordinal));

                if (entry is null) return;
                if (IsExpired(entry.CachedAt)) return;

                v = entry.Schema with
                {
                    CachedAt = entry.CachedAt
                };
                ca = entry.CachedAt;
                found = true;
            });

            if (found)
            {
                value = v;
                cachedAt = ca;
            }
            return found;
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Failed to read cached schema for {Id} from {Path}.", connectionId, _cacheSchemaGate.Path);
            return false;
        }
    }

    public void SetSchema(
        string connectionId,
        string? database,
        DatabaseSchemaInfo value)
    {
        if (string.IsNullOrWhiteSpace(connectionId)) return;

        try
        {
            _cacheSchemaGate.WithGate(() =>
            {
                var file = _cacheSchemaGate.Load(() => new DatabaseSchemaCacheFile([], []));
                var cachedAt = DateTimeOffset.UtcNow;
                var entry = new CachedSchemaEntry(connectionId, database, cachedAt, value);

                var idx = file.Schemas.FindIndex(e =>
                    string.Equals(e.ConnectionId, connectionId, StringComparison.Ordinal) &&
                    string.Equals(e.Database, database, StringComparison.Ordinal));

                if (idx >= 0)
                {
                    // An unchanged snapshot still has to have its timestamp
                    // refreshed: the timestamp is how a reader knows the
                    // database was reached at that moment, and a frozen one
                    // makes the entry look stale forever - so the read service
                    // keeps reporting "refreshing" and the dashboard keeps
                    // retrying against a database that answered fine.
                    //
                    // The write is skipped only while the timestamp is still
                    // inside the freshness window, because then the file
                    // already says what the write would say.
                    if (EntriesEqual(file.Schemas[idx], entry))
                    {
                        if (DateTimeOffset.UtcNow - file.Schemas[idx].CachedAt < IDatabaseReadCache.FreshWindow)
                        {
                            return;
                        }

                        file.Schemas[idx] = entry;
                    }
                    else
                    {
                        file.Schemas[idx] = entry;
                    }
                }
                else
                {
                    file.Schemas.Add(entry);
                }

                PruneSchema(file);
                _cacheSchemaGate.Save(file);
            });
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Failed to write cached schema for {Id} to {Path}.", connectionId, _cacheSchemaGate.Path);
        }
    }

    public bool TryGetQuery(
        string connectionId,
        string? database,
        int maxRows,
        string sql,
        out QueryResult? value,
        out DateTimeOffset? cachedAt)
    {
        value = null;
        cachedAt = null;

        if (string.IsNullOrWhiteSpace(sql)) return false;

        try
        {
            var found = false;
            QueryResult? v = null;
            DateTimeOffset? ca = null;
            _cacheQueryGate.WithGate(() =>
            {
                var file = _cacheQueryGate.Load(() => new DatabaseQueryCacheFile([]));
                var hash = HashSql(sql);
                var entry = file.Queries.FirstOrDefault(e =>
                    string.Equals(e.ConnectionId, connectionId, StringComparison.Ordinal) &&
                    string.Equals(e.Database, database, StringComparison.Ordinal) &&
                    e.MaxRows == maxRows &&
                    string.Equals(e.SqlHash, hash, StringComparison.Ordinal));

                if (entry is null) return;
                if (IsExpired(entry.CachedAt)) return;

                var rows = entry.Rows
                    .Select(row => (IReadOnlyList<object?>)row.Select(JsonCell.ToClrValue).ToList())
                    .ToList();

                v = new QueryResult(entry.Columns, rows, entry.Truncated)
                {
                    FromCache = true,
                    CachedAt = entry.CachedAt
                };
                ca = entry.CachedAt;
                found = true;
            });

            if (found)
            {
                value = v;
                cachedAt = ca;
            }
            return found;
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Failed to read cached query for {Id} from {Path}.", connectionId, _cacheQueryGate.Path);
            return false;
        }
    }

    public void SetQuery(
        string connectionId,
        string? database,
        int maxRows,
        string sql,
        QueryResult value)
    {
        if (string.IsNullOrWhiteSpace(connectionId) || string.IsNullOrWhiteSpace(sql)) return;

        try
        {
            _cacheQueryGate.WithGate(() =>
            {
                var file = _cacheQueryGate.Load(() => new DatabaseQueryCacheFile([]));
                var cachedAt = DateTimeOffset.UtcNow;
                var rows = value.Rows
                    .Select(row => (IReadOnlyList<JsonElement>)row
                        .Select(ToJsonElement).ToList())
                    .ToList();

                var entry = new CachedQueryEntry(
                    connectionId,
                    database,
                    maxRows,
                    HashSql(sql),
                    cachedAt,
                    value.Columns,
                    rows,
                    value.Truncated);

                var idx = file.Queries.FindIndex(e =>
                    string.Equals(e.ConnectionId, connectionId, StringComparison.Ordinal) &&
                    string.Equals(e.Database, database, StringComparison.Ordinal) &&
                    e.MaxRows == maxRows &&
                    string.Equals(e.SqlHash, entry.SqlHash, StringComparison.Ordinal));

                if (idx >= 0)
                {
                    // The same rule as the schema cache: an unchanged result
                    // still needs a fresh timestamp, or it reads as stale
                    // forever. The write is skipped only while the timestamp
                    // is still inside the freshness window.
                    if (EntriesEqual(file.Queries[idx], entry))
                    {
                        if (DateTimeOffset.UtcNow - file.Queries[idx].CachedAt < IDatabaseReadCache.FreshWindow)
                        {
                            return;
                        }

                        file.Queries[idx] = entry;
                    }
                    else
                    {
                        file.Queries[idx] = entry;
                    }
                }
                else
                {
                    file.Queries.Add(entry);
                    CapQueryEntries(file, connectionId);
                }

                PruneQuery(file);
                _cacheQueryGate.Save(file);
            });
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Failed to write cached query for {Id} to {Path}.", connectionId, _cacheQueryGate.Path);
        }
    }

    public bool TryGetDatabaseList(
        string connectionId,
        out IReadOnlyList<string>? value,
        out DateTimeOffset? cachedAt)
    {
        value = null;
        cachedAt = null;

        try
        {
            var found = false;
            IReadOnlyList<string>? v = null;
            DateTimeOffset? ca = null;
            _cacheSchemaGate.WithGate(() =>
            {
                var file = _cacheSchemaGate.Load(() => new DatabaseSchemaCacheFile([], []));
                var entry = file.DatabaseLists.FirstOrDefault(e =>
                    string.Equals(e.ConnectionId, connectionId, StringComparison.Ordinal));

                if (entry is null) return;
                if (IsExpired(entry.CachedAt)) return;

                v = entry.Databases;
                ca = entry.CachedAt;
                found = true;
            });

            if (found)
            {
                value = v;
                cachedAt = ca;
            }
            return found;
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Failed to read cached database list for {Id} from {Path}.", connectionId, _cacheSchemaGate.Path);
            return false;
        }
    }

    public void SetDatabaseList(
        string connectionId,
        IReadOnlyList<string> value)
    {
        if (string.IsNullOrWhiteSpace(connectionId)) return;

        try
        {
            _cacheSchemaGate.WithGate(() =>
            {
                var file = _cacheSchemaGate.Load(() => new DatabaseSchemaCacheFile([], []));
                var cachedAt = DateTimeOffset.UtcNow;
                var entry = new CachedDatabaseListEntry(connectionId, cachedAt, value);

                var idx = file.DatabaseLists.FindIndex(e =>
                    string.Equals(e.ConnectionId, connectionId, StringComparison.Ordinal));

                if (idx >= 0)
                {
                    // The same rule as the schema cache: an unchanged list
                    // still needs a fresh timestamp, or it reads as stale
                    // forever.
                    if (EntriesEqual(file.DatabaseLists[idx], entry))
                    {
                        if (DateTimeOffset.UtcNow - file.DatabaseLists[idx].CachedAt < IDatabaseReadCache.FreshWindow)
                        {
                            return;
                        }

                        file.DatabaseLists[idx] = entry;
                    }
                    else
                    {
                        file.DatabaseLists[idx] = entry;
                    }
                }
                else
                {
                    file.DatabaseLists.Add(entry);
                }

                PruneSchema(file);
                _cacheSchemaGate.Save(file);
            });
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Failed to write cached database list for {Id} to {Path}.", connectionId, _cacheSchemaGate.Path);
        }
    }

    public void InvalidateConnection(string connectionId)
    {
        if (string.IsNullOrWhiteSpace(connectionId)) return;

        try
        {
            // One lock, both files: forgetting a connection must either forget
            // it everywhere or fail loudly, never leave the query file still
            // holding entries for a connection that no longer exists.
            _cacheSchemaGate.Lock.Run(() =>
            {
                var schemaFile = _cacheSchemaGate.Load(() => new DatabaseSchemaCacheFile([], []));
                var changed = false;
                if (schemaFile.Schemas.RemoveAll(e =>
                    string.Equals(e.ConnectionId, connectionId, StringComparison.Ordinal)) > 0) changed = true;
                if (schemaFile.DatabaseLists.RemoveAll(e =>
                    string.Equals(e.ConnectionId, connectionId, StringComparison.Ordinal)) > 0) changed = true;
                if (changed) _cacheSchemaGate.Save(schemaFile);

                var queryFile = _cacheQueryGate.Load(() => new DatabaseQueryCacheFile([]));
                if (queryFile.Queries.RemoveAll(e =>
                    string.Equals(e.ConnectionId, connectionId, StringComparison.Ordinal)) > 0)
                {
                    _cacheQueryGate.Save(queryFile);
                }
            });
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Failed to invalidate cached entries for {Id}.", connectionId);
        }
    }

    public void Dispose()
    {
    }

    private static bool IsExpired(DateTimeOffset cachedAt)
    {
        return DateTimeOffset.UtcNow - cachedAt > IDatabaseReadCache.DefaultMaxAge;
    }

    private static string HashSql(string sql)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(sql));
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }

    private static JsonElement ToJsonElement(object? value)
    {
        if (value is JsonElement je) return je;
        return JsonSerializer.SerializeToElement(value, JsonDefaults.Shared);
    }

    private static void CapQueryEntries(DatabaseQueryCacheFile file, string connectionId)
    {
        const int Cap = 200;
        var mine = file.Queries
            .Where(e => string.Equals(e.ConnectionId, connectionId, StringComparison.Ordinal))
            .ToList();

        if (mine.Count <= Cap) return;

        var toDrop = mine
            .OrderBy(e => e.CachedAt)
            .Take(mine.Count - Cap)
            .ToHashSet();

        file.Queries.RemoveAll(e => toDrop.Contains(e));
    }

    private static void PruneSchema(DatabaseSchemaCacheFile file)
    {
        file.Schemas.RemoveAll(e => IsExpired(e.CachedAt));
        file.DatabaseLists.RemoveAll(e => IsExpired(e.CachedAt));
    }

    private static void PruneQuery(DatabaseQueryCacheFile file)
    {
        file.Queries.RemoveAll(e => IsExpired(e.CachedAt));
    }

    private static bool EntriesEqual(CachedSchemaEntry a, CachedSchemaEntry b)
    {
        return a.Database == b.Database &&
               JsonSerializer.Serialize(a.Schema, JsonDefaults.Shared) ==
               JsonSerializer.Serialize(b.Schema, JsonDefaults.Shared);
    }

    private static bool EntriesEqual(CachedQueryEntry a, CachedQueryEntry b)
    {
        if (a.Columns.Count != b.Columns.Count) return false;
        if (a.Truncated != b.Truncated) return false;
        if (a.Rows.Count != b.Rows.Count) return false;
        if (!a.Columns.SequenceEqual(b.Columns)) return false;
        return JsonSerializer.Serialize(a.Rows, JsonDefaults.Shared) ==
               JsonSerializer.Serialize(b.Rows, JsonDefaults.Shared);
    }

    private static bool EntriesEqual(CachedDatabaseListEntry a, CachedDatabaseListEntry b)
    {
        return a.Databases.SequenceEqual(b.Databases);
    }
}
