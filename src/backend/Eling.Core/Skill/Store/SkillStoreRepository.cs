namespace Eling.Core.Skill.Store;

/// <summary>
/// A configured remote skill repository (the skill store): a kebab-case
/// <paramref name="Key"/> naming it, an https git <paramref name="Url"/> (or an
/// absolute local path for tests), an optional branch/tag
/// <paramref name="Ref"/>, an optional subfolder <paramref name="PathFilter"/>,
/// and an enable switch. Credentials are never part of this model.
/// </summary>
public sealed record SkillStoreRepository(
    string Key,
    string Url,
    string? Ref = null,
    string? PathFilter = null,
    bool Enabled = true);

