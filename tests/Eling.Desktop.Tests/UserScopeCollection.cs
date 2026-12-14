namespace Eling.Desktop.Tests;

/// <summary>
/// Tests that point ELING_USER_SCOPE at a temp directory share one process-wide
/// environment variable, so they must never run in parallel with each other.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class UserScopeCollection
{
    public const string Name = "UserScope";
}
