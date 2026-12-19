using Eling.Core.Apiker;
using MemoryRecord = Eling.Core.Memory.Memory;

namespace Eling.Core.Backup;

/// <summary>
/// Everything the backup covers, gathered from the live stores: the Apiker
/// workspace, its presets and the GLOBAL memories. Nothing project-scoped is
/// ever passed in here.
/// </summary>
public sealed record BackupPayload(
    ApikerSnapshot Apiker,
    IReadOnlyList<ApikerPreset> Presets,
    IReadOnlyList<MemoryRecord> Memories);
