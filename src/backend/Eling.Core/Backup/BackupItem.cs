namespace Eling.Core.Backup;

/// <summary>
/// One item in the mirror: its kind, its stable id, the workspace-relative
/// path it is written to (forward slashes) and the exact bytes as text.
/// </summary>
public sealed record BackupItem(
    string Kind,
    string Id,
    string RelativePath,
    string Content);
