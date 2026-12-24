using Eling.Core.Backup;

namespace Eling.Backend.Backup;

/// <summary>
/// The outcome of one backup run: whether the snapshot or the remote changed,
/// what was written, and the git error when the sync did not finish.
/// <see cref="PendingDeletions"/> is filled when the run was held back because
/// it would remove a large part of the backup; nothing was written then.
/// </summary>
public sealed record DataBackupSyncReport(
    bool Ok,
    bool Changed,
    int Written,
    int Deleted,
    IReadOnlyDictionary<string, int> Counts,
    string? HeadHash,
    string? Error,
    IReadOnlyList<BackupDeletion>? PendingDeletions = null);
