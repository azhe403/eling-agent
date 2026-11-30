namespace Eling.Backend.Mcp.Tools;

/// <summary>The result of importing a curl command into the Scratchpad.</summary>
public sealed record ApikerImportCurlResult(
    bool Ok,
    string? Error,
    IReadOnlyList<string> UnsupportedFlags,
    string? EntryId);
