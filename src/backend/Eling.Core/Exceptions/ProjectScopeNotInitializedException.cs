namespace Eling.Core.Exceptions;

/// <summary>
/// Thrown when a project-scope write is attempted while this workspace has no
/// <c>.eling</c> of its own. With parent scopes in the chain the message names
/// them and points at <c>project=&lt;name&gt;</c>; with none, it asks for consent
/// before <c>memory_init_project</c> creates the directory.
/// </summary>
public sealed class ProjectScopeNotInitializedException(string cwd, IReadOnlyList<string>? parentNames = null)
    : InvalidOperationException(MessageFor(cwd, parentNames))
{
    public string Cwd { get; } = cwd;

    /// <summary>Logical names of the parent scopes in the chain; empty when there are none.</summary>
    public IReadOnlyList<string> ParentNames { get; } = parentNames ?? [];

    /// <summary>The message for an unscoped workspace, with or without parent scopes.</summary>
    public static string MessageFor(string cwd, IReadOnlyList<string>? parentNames) =>
        parentNames is { Count: > 0 }
            ? $"No project scope of its own at '{cwd}'. Parent scope(s) available: {string.Join(", ", parentNames)}. Retry with scope=\"project\" and project=<name> to save into one of them. A separate scope for this folder needs user consent first, then memory_init_project."
            : $"No project scope initialized at '{cwd}'. Ask the user for approval, then call memory_init_project.";
}
