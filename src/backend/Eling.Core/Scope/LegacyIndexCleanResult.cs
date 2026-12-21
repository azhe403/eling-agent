namespace Eling.Core.Scope;

/// <summary>What one pass over the orphaned index databases did.</summary>
/// <param name="DeletedFiles">Files removed, sidecars included.</param>
/// <param name="FreedBytes">Total size of the removed files.</param>
/// <param name="LockedDatabases">Databases left alone because another process still holds them.</param>
public sealed record LegacyIndexCleanResult(
    int DeletedFiles,
    long FreedBytes,
    int LockedDatabases);
