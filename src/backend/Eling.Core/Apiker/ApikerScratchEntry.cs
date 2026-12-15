namespace Eling.Core.Apiker;

/// <summary>A curl import in the Scratchpad; it belongs to no module.</summary>
public sealed record ApikerScratchEntry(
    string Id,
    string Name,
    IReadOnlyList<ApikerHttpStep> Steps,
    IReadOnlyList<string> UnsupportedFlags,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    string? Folder = null);
