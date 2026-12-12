namespace Eling.Core.Skill.Store;

/// <summary>
/// One skill installed from the store, as the dashboard lists it: the
/// repository and commit it was installed at, the repository's current HEAD
/// (null when no snapshot exists), and whether an update is available.
/// </summary>
public sealed record InstalledStoreSkill(
    string Name,
    string RepoKey,
    string InstalledCommit,
    string? CurrentCommit,
    bool UpdateAvailable);
