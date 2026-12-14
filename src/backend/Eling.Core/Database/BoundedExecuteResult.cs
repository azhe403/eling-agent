namespace Eling.Core.Database;

/// <summary>
/// What a bounded write came to: how many rows it affected, and whether that
/// count was committed. A rolled-back result changed nothing - the count is
/// what WOULD have changed, reported so the caller can say why it stopped.
/// </summary>
public sealed record BoundedExecuteResult(
    int AffectedRows,
    bool Committed)
{
    public static BoundedExecuteResult CommittedRows(int affected) => new(affected, true);

    public static BoundedExecuteResult RolledBack(int affected) => new(affected, false);
}
