namespace Eling.Core.Database.SqlFiles;

/// <summary>
/// Shared store for dashboard SQL query files. Every process reads and writes
/// the same file, so mutations are serialized and version-checked.
/// </summary>
public interface ISqlFileStore
{
    Task<IReadOnlyList<SqlFile>> ListAsync(CancellationToken ct = default);

    Task<SqlFile?> GetAsync(string id, CancellationToken ct = default);

    Task<SqlFile> CreateAsync(
        string name,
        string sql,
        string? connectionId,
        string? database,
        CancellationToken ct = default,
        string source = "new");

    Task<SqlFile> UpdateAsync(
        string id,
        int expectedVersion,
        string name,
        string? sql,
        string? connectionId,
        string? database,
        CancellationToken ct = default);

    Task<bool> DeleteAsync(string id, CancellationToken ct = default);
}
