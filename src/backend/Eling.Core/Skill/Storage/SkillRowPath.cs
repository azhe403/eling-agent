namespace Eling.Core.Skill.Storage;

/// <summary>
/// One index row's stored location: the relative <c>body_path</c> plus the
/// source it belongs to (<c>source_upstream</c> empty = the Eling catalog,
/// otherwise the discovered source and its root). Resolve with
/// <see cref="SkillPathResolver"/>.
/// </summary>
public sealed record SkillRowPath(
    string BodyPath,
    string SourceUpstream,
    string? SourceRoot);
