namespace Eling.Backend.Apiker;

/// <summary>Body for saving a parsed curl command in the Scratchpad or a module.</summary>
public sealed record ApikerScratchRequest(
    string Name,
    string Command,
    // A module import may land in one of its folders; the Scratchpad ignores it.
    string? Folder = null);
