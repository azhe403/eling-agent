namespace Eling.Core.Skill.Store;

/// <summary>
/// Fetches the configured skill-store repositories into their local cache.
/// Read-only against the remotes; a failed repository keeps its snapshot.
/// </summary>
public interface ISkillStoreService
{
    Task<SkillStoreSyncReport> SyncAsync(CancellationToken ct = default);

    /// <summary>
    /// Fetches only the enabled repositories that opted into auto-sync. Run by
    /// the dashboard owner on a timer; a manual sync still covers all enabled
    /// repositories.
    /// </summary>
    Task<SkillStoreSyncReport> SyncAutoAsync(CancellationToken ct = default);

    /// <summary>The cached repository's current HEAD commit, or null when it has no snapshot.</summary>
    Task<string?> GetHeadCommitAsync(string repoKey, CancellationToken ct = default);

    /// <summary>
    /// Installed store skills under the catalog, with update availability.
    /// <paramref name="skillsDirectory"/> overrides the machine catalog (tests).
    /// </summary>
    Task<IReadOnlyList<InstalledStoreSkill>> ListInstalledAsync(string? skillsDirectory = null, CancellationToken ct = default);

    /// <summary>Absolute cache folder of one store repository's snapshot.</summary>
    string ResolveCachePath(string repoKey);

    /// <summary>
    /// Fetches a repository into its cache and counts its SKILL.md folders,
    /// so a repository is only saved once it is proven reachable and
    /// skill-shaped. Throws <see cref="SkillStoreFetchException"/> when it
    /// cannot be fetched.
    /// </summary>
    Task<int> ProbeAsync(SkillStoreRepository repository, CancellationToken ct = default);
}
