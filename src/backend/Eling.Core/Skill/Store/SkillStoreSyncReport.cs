namespace Eling.Core.Skill.Store;

/// <summary>
/// Outcome of one store sync: how many repositories were refreshed, how many
/// failed, and one human-readable error per failure.
/// </summary>
public sealed record SkillStoreSyncReport(
    int Refreshed,
    int Failed,
    IReadOnlyList<string> Errors);
