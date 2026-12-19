namespace Eling.Core.Backup;

/// <summary>
/// What one snapshot write changed. <see cref="Changed"/> is false when the
/// mirror already held exactly this content - the case that must stay a git
/// no-op.
/// </summary>
public sealed record BackupWriteResult(
    bool Changed,
    string ContentHash,
    IReadOnlyDictionary<string, int> Counts,
    int Written,
    int Deleted);
