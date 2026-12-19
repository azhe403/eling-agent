namespace Eling.Core.Backup;

/// <summary>One commit in the backup mirror's history, for the dashboard log.</summary>
public sealed record GitCommitInfo(
    string Hash,
    string Subject,
    string Author,
    DateTimeOffset CommittedAt);

/// <summary>The outcome of one mirror sync.</summary>
public sealed record GitSyncResult(
    bool Success,
    bool Pushed,
    string? HeadHash,
    string? Error);
