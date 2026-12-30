namespace Eling.Backend.Apiker;

/// <summary>One node change: <see cref="Open"/> true means the node is expanded.</summary>
public sealed record ApikerTreeStateChange
{
    /// <summary>One of the four section names; see <c>ApikerTreeStateStore</c>.</summary>
    public string Section { get; init; } = "";

    /// <summary>The node id; ignored for scratchCollapsed.</summary>
    public string? Key { get; init; }

    public bool Open { get; init; }
}
