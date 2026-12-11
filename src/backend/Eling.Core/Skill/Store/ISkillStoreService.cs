namespace Eling.Core.Skill.Store;

/// <summary>
/// Fetches the configured skill-store repositories into their local cache.
/// Read-only against the remotes; a failed repository keeps its snapshot.
/// </summary>
public interface ISkillStoreService
{
    Task<SkillStoreSyncReport> SyncAsync(CancellationToken ct = default);
}
