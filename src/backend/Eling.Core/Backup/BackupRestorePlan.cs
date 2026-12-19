using Eling.Core.Apiker;
using MemoryRecord = Eling.Core.Memory.Memory;

namespace Eling.Core.Backup;

/// <summary>
/// What a restore would do: import items the local store does not have,
/// report same-id conflicts (local wins), and - only when asked - list the
/// local-only items a prune would delete.
/// </summary>
public sealed record BackupRestorePlan(
    IReadOnlyList<ApikerModule> ModulesToImport,
    IReadOnlyList<ApikerRequest> RequestsToImport,
    IReadOnlyList<ApikerEnvironment> EnvironmentsToImport,
    IReadOnlyList<ApikerPreset> PresetsToImport,
    IReadOnlyList<MemoryRecord> MemoriesToImport,
    IReadOnlyList<RestoreConflict> Conflicts,
    IReadOnlyList<RestorePrune> Prunable,
    int Identical)
{
    public int ImportCount =>
        ModulesToImport.Count
        + RequestsToImport.Count
        + EnvironmentsToImport.Count
        + PresetsToImport.Count
        + MemoriesToImport.Count;

    public bool HasChanges => ImportCount > 0 || Prunable.Count > 0;
}
