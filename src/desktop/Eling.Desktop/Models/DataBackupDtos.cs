using System;
using System.Collections.Generic;

namespace Eling.Desktop.Models;

public sealed record DataBackupSettingsDto(
    string RemoteUrl,
    bool HasToken,
    bool TokenFromEnvironment,
    bool Enabled,
    int DebounceSeconds,
    string MirrorDirectory,
    bool IsConfigured);

public sealed record DataBackupRunDto(
    DateTimeOffset? LastSyncAt,
    bool? LastSucceeded,
    string? LastError);

public sealed record BackupCommitDto(
    string Hash,
    string Subject,
    DateTimeOffset CommittedAt)
{
    public string Detail => $"{(Hash.Length > 8 ? Hash[..8] : Hash)} · {CommittedAt.ToLocalTime():g}";
}

public sealed record DataBackupStatusDto(
    DataBackupSettingsDto Settings,
    DataBackupRunDto LastRun,
    List<BackupCommitDto> Commits);

public sealed record BackupDeletionDto(
    string Kind,
    int Existing,
    int Deleted)
{
    public string Text => $"{Deleted} of {Existing} {Kind} would be deleted";
}

public sealed record DataBackupSyncDto(
    bool Ok,
    bool Changed,
    int Written,
    int Deleted,
    string? Error,
    List<BackupDeletionDto>? PendingDeletions);

public sealed record RestoreConflictDto(
    string Kind,
    string Id,
    string Label);

public sealed record DataBackupRestoreDto(
    bool Ok,
    string? Error,
    Dictionary<string, int> Imported,
    Dictionary<string, int> Pruned,
    List<RestoreConflictDto> Conflicts,
    List<string> Errors,
    int Identical);
