namespace Eling.Core.Scope;

/// <summary>
/// Removes rebuildable index databases that moved to the indexes folder and are
/// no longer read: the old docs.db beside the data root and the old audit index
/// inside the audit folder. A database another process still holds is skipped,
/// so an older build that is still running keeps working and the next start
/// tries again.
/// </summary>
public static class LegacyIndexCleaner
{
    private static readonly string[] Sidecars = ["", "-wal", "-shm", "-journal"];

    public static LegacyIndexCleanResult Clean(IEnumerable<string> databasePaths)
    {
        var deleted = 0;
        long freed = 0;
        var locked = 0;

        foreach (var database in databasePaths)
        {
            if (!File.Exists(database)) continue;

            if (!IsFree(database))
            {
                locked++;
                continue;
            }

            // Sidecars go first so a half-removed database never leaves a stale
            // journal that a recreated file could pick up.
            foreach (var suffix in Sidecars.Reverse())
            {
                var path = database + suffix;
                if (!File.Exists(path)) continue;
                var length = new FileInfo(path).Length;
                if (!TryDelete(path))
                {
                    locked++;
                    break;
                }

                deleted++;
                freed += length;
            }
        }

        return new LegacyIndexCleanResult(deleted, freed, locked);
    }

    public static LegacyIndexCleanResult CleanDefaults()
        => Clean([
            Path.Combine(ElingPaths.ResolveDataDir(), "docs.db"),
            Path.Combine(ElingPaths.ResolveAuditDir(), "audit-index.db")
        ]);

    private static bool IsFree(string path)
    {
        try
        {
            // An exclusive open fails while any other process has the file open.
            using var probe = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            return true;
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static bool TryDelete(string path)
    {
        try
        {
            File.Delete(path);
            return true;
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }
}
