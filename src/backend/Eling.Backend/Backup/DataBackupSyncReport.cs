namespace Eling.Backend.Backup;

/// <summary>
/// The outcome of one backup run: whether the snapshot or the remote changed,
/// what was written, and the git error when the sync did not finish.
/// </summary>
public sealed record DataBackupSyncReport(
    bool Ok,
    bool Changed,
    int Written,
    int Deleted,
    IReadOnlyDictionary<string, int> Counts,
    string? HeadHash,
    string? Error);
