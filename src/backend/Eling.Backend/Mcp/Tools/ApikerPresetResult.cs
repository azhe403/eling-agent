namespace Eling.Backend.Mcp.Tools;

/// <summary>The outcome of a preset write: ok, a coded error, or the saved identity.</summary>
public sealed record ApikerPresetResult(
    bool Ok,
    string? Error,
    string? Id,
    string? Name);
