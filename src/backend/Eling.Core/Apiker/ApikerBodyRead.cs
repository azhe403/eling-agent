namespace Eling.Core.Apiker;

/// <summary>The capped result of reading one response body.</summary>
public sealed record ApikerBodyRead(
    string? Text,
    bool IsBinary,
    bool Truncated,
    /// <summary>The kept bytes as base64 when IsBinary, so a viewer can show or save them; null for text.</summary>
    string? Base64 = null);
