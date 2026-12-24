namespace Eling.Core.Backup;

/// <summary>
/// How many of one kind's items the mirror holds, and how many of those the
/// next snapshot would remove. <see cref="Kind"/> is the count key used in the
/// reports (modules, requests, environments, presets, memories).
/// </summary>
public sealed record BackupDeletion(
    string Kind,
    int Existing,
    int Deleted);
