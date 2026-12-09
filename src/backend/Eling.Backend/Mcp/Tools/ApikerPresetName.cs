namespace Eling.Backend.Mcp.Tools;

/// <summary>A preset as agents may see it: identity only, never the saved inputs.</summary>
public sealed record ApikerPresetName(
    string Id,
    string RequestId,
    string Name);
