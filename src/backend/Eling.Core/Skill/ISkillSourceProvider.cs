using Eling.Core.Scope;

namespace Eling.Core.Skill;

/// <summary>
/// Supplies the agentic source roots to scan in addition to the Eling catalog.
/// Evaluated per scan, so a root that appears later is picked up without a
/// restart. Implementations never create or modify a root.
/// </summary>
public interface ISkillSourceProvider
{
    IReadOnlyList<SkillSourceDescriptor> GetSources();
}
