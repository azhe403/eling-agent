using Eling.Core.Backup;

namespace Eling.Backend.Backup;

/// <summary>
/// The outcome of one restore. <see cref="Imported"/> and <see cref="Pruned"/>
/// are per-kind counts (modules, requests, environments, presets, memories);
/// <see cref="Conflicts"/> are same-id items left untouched because the local
/// value wins; <see cref="Errors"/> are unreadable files in the mirror.
/// </summary>
public sealed record DataBackupRestoreReport(
    bool Ok,
    string? Error,
    IReadOnlyDictionary<string, int> Imported,
    IReadOnlyDictionary<string, int> Pruned,
    IReadOnlyList<RestoreConflict> Conflicts,
    IReadOnlyList<string> Errors,
    int Identical);
