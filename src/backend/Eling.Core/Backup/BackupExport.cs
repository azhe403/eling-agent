namespace Eling.Core.Backup;

/// <summary>The exporter's output: ordered items, their combined hash and counts.</summary>
public sealed record BackupExport(
    IReadOnlyList<BackupItem> Items,
    string ContentHash,
    IReadOnlyDictionary<string, int> Counts);
