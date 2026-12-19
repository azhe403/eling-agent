namespace Eling.Core.Backup;

/// <summary>
/// MANIFEST.json: the snapshot's schema version, when its content last
/// changed, a hash of everything it holds and per-collection counts. The
/// timestamp is preserved while the hash is unchanged, so re-exporting
/// identical data rewrites nothing and produces no git commit.
/// </summary>
public sealed record BackupManifest(
    int SchemaVersion,
    DateTimeOffset ExportedAt,
    string ContentHash,
    IReadOnlyDictionary<string, int> Counts);
