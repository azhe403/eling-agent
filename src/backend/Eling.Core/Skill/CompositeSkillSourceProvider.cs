using Eling.Core.Scope;

namespace Eling.Core.Skill;

/// <summary>
/// Concatenates several source providers (local discovery, the store cache,
/// …) in order, de-duplicated by absolute root path so one folder is never
/// scanned twice.
/// </summary>
public sealed class CompositeSkillSourceProvider : ISkillSourceProvider
{
    private readonly IReadOnlyList<ISkillSourceProvider> _providers;

    public CompositeSkillSourceProvider(params ISkillSourceProvider[] providers)
    {
        ArgumentNullException.ThrowIfNull(providers);
        _providers = providers.Where(p => p is not null).ToList();
    }

    public IReadOnlyList<SkillSourceDescriptor> GetSources()
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var sources = new List<SkillSourceDescriptor>();
        foreach (var provider in _providers)
        {
            foreach (var source in provider.GetSources())
            {
                if (seen.Add(Path.GetFullPath(source.RootPath)))
                {
                    sources.Add(source);
                }
            }
        }

        return sources;
    }
}
