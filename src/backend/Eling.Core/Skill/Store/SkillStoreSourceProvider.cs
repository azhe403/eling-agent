using Eling.Core.Scope;

namespace Eling.Core.Skill.Store;

/// <summary>
/// Turns the configured store repositories into scan sources: each enabled
/// repository whose cache already exists contributes a
/// <c>store-&lt;repoKey&gt;</c> root. Nothing is created or fetched here.
/// </summary>
public sealed class SkillStoreSourceProvider : ISkillSourceProvider
{
    private readonly SkillStoreConfigStore _skillStoreConfig;

    public SkillStoreSourceProvider(SkillStoreConfigStore config)
    {
        _skillStoreConfig = config ?? throw new ArgumentNullException(nameof(config));
    }

    public IReadOnlyList<SkillSourceDescriptor> GetSources()
    {
        var sources = new List<SkillSourceDescriptor>();
        foreach (var repository in _skillStoreConfig.List())
        {
            if (!repository.Enabled)
            {
                continue;
            }

            var cache = _skillStoreConfig.ResolveCachePath(repository.Key);
            if (Directory.Exists(cache))
            {
                // The key names the row (store-official); the upstream is the
                // identity every consumer checks (store:official).
                // A repository keeps its skills in subfolders, so store roots
                // are scanned recursively (a local agent root is not).
                sources.Add(new SkillSourceDescriptor(
                    $"store-{repository.Key}", cache, $"store:{repository.Key}", Recursive: true));
            }
        }

        return sources;
    }
}
