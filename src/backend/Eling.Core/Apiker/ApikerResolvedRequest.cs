namespace Eling.Core.Apiker;

/// <summary>A request with its environment applied, ready to send.</summary>
public sealed record ApikerResolvedRequest(
    string Url,
    string Method,
    IReadOnlyList<ApikerHeader> Headers,
    string? Body);
