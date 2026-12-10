namespace Eling.Core.Scope;

/// <summary>
/// A local agentic skill source root discovered under the user home: the
/// source key (kebab-case, also the provenance <c>upstream</c> value) and the
/// absolute root folder holding <c>{name}/SKILL.md</c> skill folders.
/// </summary>
public sealed record SkillSourceDescriptor(
    string Key,
    string RootPath);
