namespace Eling.Backend.Tests;

/// <summary>
/// Serializes tests that mutate process-wide GIT_* environment variables, so
/// the mutation cannot leak into other tests that shell out to git.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class GitEnvironmentCollection
{
    public const string Name = "GitEnvironment";
}
