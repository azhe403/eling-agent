namespace Eling.Backend.Mcp.Tools;

/// <summary>Client-safe projection: an addressable item, nothing about its contents.</summary>
public sealed record ApikerRequestName(
    string Id,
    string Name);
