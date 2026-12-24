namespace Eling.Core.Backup;

/// <summary>
/// Tells an ordinary clean-up from a snapshot of a machine that has lost its
/// data or never had it. A snapshot mirrors deletions, so without this check a
/// new, empty machine would remove everything the backup holds.
/// </summary>
/// <remarks>
/// Judged per kind: losing every preset is only a sliver of the total when the
/// workspace has thousands of requests.
/// </remarks>
public static class BackupDeletionGuard
{
    /// <summary>Removing a whole kind is suspicious from this many items on.</summary>
    public const int MinItemsWhenEmptied = 3;

    /// <summary>Removing part of a kind is suspicious from this many items on...</summary>
    public const int MinItemsWhenReduced = 5;

    /// <summary>...when it is also more than this share of the kind.</summary>
    public const double MaxShare = 0.10;

    /// <summary>The deletions that need a person's confirmation; empty when the snapshot is safe.</summary>
    public static IReadOnlyList<BackupDeletion> Suspicious(IEnumerable<BackupDeletion> deletions)
    {
        ArgumentNullException.ThrowIfNull(deletions);
        return [.. deletions.Where(IsSuspicious)];
    }

    private static bool IsSuspicious(BackupDeletion deletion)
        => deletion.Deleted >= deletion.Existing
            ? deletion.Deleted >= MinItemsWhenEmptied
            : deletion.Deleted >= MinItemsWhenReduced
                && deletion.Deleted > deletion.Existing * MaxShare;
}
