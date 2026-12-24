namespace Eling.Backend.Backup;

/// <summary>
/// A partial settings update: null leaves a field alone, an empty token keeps
/// the stored one (a settings form can round-trip without the secret), and
/// <see cref="ClearToken"/> removes it explicitly.
/// </summary>
public sealed record DataBackupSettingsRequest(
    string? RemoteUrl,
    string? Token,
    bool? Enabled,
    int? DebounceSeconds,
    bool? ClearToken);

/// <summary>
/// A manual backup run. <see cref="ConfirmDeletions"/> lets it remove a
/// suspiciously large part of the backup, which is refused otherwise.
/// </summary>
public sealed record DataBackupSyncRequest(bool ConfirmDeletions);

/// <summary>
/// A restore call. <see cref="Prune"/> deletes local-only items and therefore
/// also needs <see cref="ConfirmPrune"/>; without them the restore is
/// import-only and never deletes anything.
/// </summary>
public sealed record DataBackupRestoreRequest(
    bool Prune,
    bool ConfirmPrune);
