using Eling.Core.Backup;

namespace Eling.Backend.Backup;

/// <summary>The last run this process performed; the git history fills the gaps after a restart.</summary>
public sealed record DataBackupRunStatus(
    DateTimeOffset? LastSyncAt,
    bool? LastSucceeded,
    string? LastError,
    string? LastHeadHash);

/// <summary>What the Settings card renders: configuration, last run and the recent commits.</summary>
public sealed record DataBackupStatus(
    DataBackupSettingsView Settings,
    DataBackupRunStatus LastRun,
    IReadOnlyList<GitCommitInfo> Commits);
