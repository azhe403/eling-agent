namespace Eling.Core.Skill.Store;

/// <summary>
/// Install marker written inside a store-installed skill folder
/// (<c>.eling-store.json</c>): which repository it came from, its path inside
/// that repository, the commit it was copied at, and when. Update detection
/// compares <paramref name="Commit"/> with the repository's current HEAD.
/// </summary>
public sealed record SkillStoreMarker(
    string RepoKey,
    string SourcePath,
    string Commit,
    DateTimeOffset InstalledAt);
