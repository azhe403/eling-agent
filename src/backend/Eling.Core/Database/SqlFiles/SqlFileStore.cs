using System.Text.Json;
using Eling.Core.Serialization;
using Microsoft.Extensions.Logging;

namespace Eling.Core.Database.SqlFiles;

/// <summary>
/// File-backed SQL file catalog. One JSON document holds every file so a
/// rename or delete cannot leave half a state behind. Every read and mutation
/// runs under one cross-process lock, and writes land atomically through a
/// temporary file followed by a move.
/// </summary>
public sealed class SqlFileStore : ISqlFileStore
{
    private readonly string _path;
    private readonly string _tempPath;
    private readonly CacheFileLock _lock;
    private readonly ILogger? _logger;

    public SqlFileStore(string filePath, ILogger? logger = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        _path = Path.GetFullPath(filePath);
        var dir = Path.GetDirectoryName(_path) ?? Directory.GetCurrentDirectory();
        _lock = new CacheFileLock(CacheFileLock.NameFor(dir, "sql-files"));
        _tempPath = $"{_path}.{Guid.NewGuid():N}.tmp";
        _logger = logger;
    }

    /// <summary>
    /// The next free generated name. Gaps left by deletion are reused, so a
    /// fresh catalog always starts at "New SQL 1".
    /// </summary>
    public static string NextName(IEnumerable<string> existing)
    {
        var used = new HashSet<string>(existing, StringComparer.OrdinalIgnoreCase);
        for (var n = 1; ; n++)
        {
            var candidate = $"New SQL {n}";
            if (!used.Contains(candidate)) return candidate;
        }
    }

    public Task<IReadOnlyList<SqlFile>> ListAsync(CancellationToken ct = default)
        => Task.FromResult(_lock.Run(() =>
        {
            ct.ThrowIfCancellationRequested();
            return (IReadOnlyList<SqlFile>)Load().Files.ToList();
        }));

    public Task<SqlFile?> GetAsync(string id, CancellationToken ct = default)
        => Task.FromResult(_lock.Run(() =>
        {
            ct.ThrowIfCancellationRequested();
            return Load().Files.FirstOrDefault(f => string.Equals(f.Id, id, StringComparison.Ordinal));
        }));

    public Task<SqlFile> CreateAsync(
        string name,
        string sql,
        string? connectionId,
        string? database,
        CancellationToken ct = default,
        string source = "new")
        => Task.FromResult(_lock.Run(() =>
        {
            ct.ThrowIfCancellationRequested();
            var file = Load();
            var finalName = string.IsNullOrWhiteSpace(name)
                ? NextName(file.Files.Select(f => f.Name))
                : name.Trim();
            var row = new SqlFile(
                Guid.NewGuid().ToString("N"),
                finalName,
                sql ?? string.Empty,
                NullIfBlank(connectionId),
                NullIfBlank(database),
                1,
                DateTimeOffset.UtcNow,
                "dashboard",
                source == "table" ? "table" : "new");
            file.Files.Add(row);
            Save(file);
            return row;
        }));

    public Task<SqlFile> UpdateAsync(
        string id,
        int expectedVersion,
        string name,
        string? sql,
        string? connectionId,
        string? database,
        CancellationToken ct = default)
        => Task.FromResult(_lock.Run(() =>
        {
            ct.ThrowIfCancellationRequested();
            var file = Load();
            var index = file.Files.FindIndex(f => string.Equals(f.Id, id, StringComparison.Ordinal));
            if (index < 0) throw new KeyNotFoundException($"SQL file '{id}' does not exist.");

            var current = file.Files[index];
            if (current.Version != expectedVersion)
            {
                throw new SqlFileVersionConflictException(id, expectedVersion, current.Version);
            }

            var updated = current with
            {
                Name = string.IsNullOrWhiteSpace(name) ? current.Name : name.Trim(),
                Sql = sql ?? string.Empty,
                ConnectionId = NullIfBlank(connectionId),
                Database = NullIfBlank(database),
                Version = current.Version + 1,
                UpdatedAt = DateTimeOffset.UtcNow,
                UpdatedBy = "dashboard"
            };
            file.Files[index] = updated;
            Save(file);
            return updated;
        }));

    public Task<bool> DeleteAsync(string id, CancellationToken ct = default)
        => Task.FromResult(_lock.Run(() =>
        {
            ct.ThrowIfCancellationRequested();
            var file = Load();
            var removed = file.Files.RemoveAll(f => string.Equals(f.Id, id, StringComparison.Ordinal)) > 0;
            if (removed) Save(file);
            return removed;
        }));

    private SqlFileStoreFile Load()
    {
        if (!File.Exists(_path)) return new SqlFileStoreFile();
        try
        {
            var json = File.ReadAllText(_path);
            if (string.IsNullOrWhiteSpace(json)) return new SqlFileStoreFile();
            return JsonSerializer.Deserialize<SqlFileStoreFile>(json, JsonDefaults.Shared) ?? new SqlFileStoreFile();
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            _logger?.LogWarning(ex, "Ignoring unreadable SQL file catalog at {Path}.", _path);
            return new SqlFileStoreFile();
        }
    }

    private void Save(SqlFileStoreFile file)
    {
        var dir = Path.GetDirectoryName(_path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        File.WriteAllText(_tempPath, JsonSerializer.Serialize(file, JsonDefaults.Shared));
        File.Move(_tempPath, _path, overwrite: true);
    }

    private static string? NullIfBlank(string? value)
        => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private sealed class SqlFileStoreFile
    {
        public List<SqlFile> Files { get; set; } = [];
    }
}
