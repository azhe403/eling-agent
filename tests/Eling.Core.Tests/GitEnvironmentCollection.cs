namespace Eling.Core.Tests;

/// <summary>
/// Every test class here that runs git. Some of them set GIT_* variables, which
/// belong to the whole process: a git command started by a class running at the
/// same time would inherit them and work on the wrong repository or index.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class GitEnvironmentCollection
{
    public const string Name = "GitEnvironment";
}
