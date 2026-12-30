namespace Eling.Backend.Apiker;

/// <summary>The shared expand/collapse position of the Apiker playground tree.</summary>
public sealed record ApikerTreeState
{
    /// <summary>Module ids that are closed; modules start open.</summary>
    public IReadOnlyList<string> CollapsedModules { get; init; } = [];

    /// <summary>Request folder keys that are open.</summary>
    public IReadOnlyList<string> OpenFolders { get; init; } = [];

    /// <summary>Scratchpad folder paths that are open.</summary>
    public IReadOnlyList<string> OpenScratchFolders { get; init; } = [];

    /// <summary>Whether the scratchpad root is closed.</summary>
    public bool ScratchCollapsed { get; init; }
}
