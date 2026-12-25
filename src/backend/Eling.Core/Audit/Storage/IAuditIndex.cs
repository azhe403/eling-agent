namespace Eling.Core.Audit.Storage;

public interface IAuditIndex
{
    Task InitializeAsync(CancellationToken cancellationToken);
    Task IndexAsync(IReadOnlyList<AuditRecord> records, CancellationToken cancellationToken);
    Task RebuildAsync(CancellationToken cancellationToken);
    Task<IReadOnlyList<AuditRecord>> QueryAsync(AuditQuery query, CancellationToken cancellationToken);

    /// <summary>
    /// The actor and action names that occur between <paramref name="from"/> and
    /// <paramref name="to"/>, in one trail or in both when <paramref name="trail"/> is null.
    /// </summary>
    Task<AuditFilterValues> ListFilterValuesAsync(
        AuditTrail? trail,
        DateTimeOffset from,
        DateTimeOffset to,
        CancellationToken cancellationToken);
}
