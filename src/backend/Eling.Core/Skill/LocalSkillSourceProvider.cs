using Eling.Core.Scope;

namespace Eling.Core.Skill;

/// <summary>
/// Exposes the agentic skill sources discovered on this machine: structural
/// discovery of skill-shaped folders under the user home (see
/// <see cref="SkillSourceDiscovery"/>). Evaluated per call, so a source that
/// appears later is picked up on the next scan without a restart. Nothing is
/// ever created or modified.
/// </summary>
public sealed class LocalSkillSourceProvider : ISkillSourceProvider
{
    /// <summary>
    /// Home override for discovery; unset means the real user profile. Test
    /// hosts point it at a scratch directory so they never read the machine's
    /// real agent folders.
    /// </summary>
    public const string SourceHomeEnvironmentVariable = "ELING_SKILL_SOURCE_HOME";

    private readonly string? _userHome;

    public LocalSkillSourceProvider(string? userHome = null)
    {
        _userHome = userHome ?? Environment.GetEnvironmentVariable(SourceHomeEnvironmentVariable);
    }

    public IReadOnlyList<SkillSourceDescriptor> GetSources() => SkillSourceDiscovery.Discover(_userHome);
}
