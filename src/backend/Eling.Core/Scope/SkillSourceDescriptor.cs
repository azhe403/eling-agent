namespace Eling.Core.Scope;

/// <summary>
/// A local agentic skill source root discovered under the user home: the
/// source key (kebab-case, also the default provenance <c>upstream</c> value,
/// used for name namespacing) and the absolute root folder holding
/// <c>{name}/SKILL.md</c> skill folders. <paramref name="Upstream"/> overrides
/// the provenance separately from the key when the two must differ (a store
/// root keys as <c>store-official</c> but stores <c>store:official</c>).
/// </summary>
public sealed record SkillSourceDescriptor(
    string Key,
    string RootPath,
    string? Upstream = null,
    bool Recursive = false);
