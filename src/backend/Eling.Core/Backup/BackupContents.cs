using Eling.Core.Apiker;
using MemoryRecord = Eling.Core.Memory.Memory;

namespace Eling.Core.Backup;

/// <summary>
/// What a mirror read produced: the typed items per collection, the files that
/// could not be parsed (reported, never silently dropped) and the manifest when
/// one is present.
/// </summary>
public sealed record BackupContents(
    IReadOnlyList<ApikerModule> Modules,
    IReadOnlyList<ApikerRequest> Requests,
    IReadOnlyList<ApikerEnvironment> Environments,
    IReadOnlyList<ApikerPreset> Presets,
    IReadOnlyList<MemoryRecord> Memories,
    IReadOnlyList<string> Errors,
    BackupManifest? Manifest)
{
    /// <summary>The same data in the shape the exporter and planner take.</summary>
    public BackupPayload ToPayload() => new(
        new ApikerSnapshot(Modules, Requests, Environments, [], []),
        Presets,
        Memories);
}
