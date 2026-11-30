namespace Eling.Core.Apiker;

/// <summary>The capped result of reading one response body.</summary>
public sealed record ApikerBodyRead(
    string? Text,
    bool IsBinary,
    bool Truncated);
