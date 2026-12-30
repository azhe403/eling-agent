namespace Eling.Core.Apiker;

/// <summary>Either the full text, or a path with its query rows (both recomposed by the server).</summary>
public sealed record ApikerPathViewRequest
{
    public string? PathOrUrl { get; init; }
    public string? Path { get; init; }
    public IReadOnlyList<ApikerPathParam>? Params { get; init; }
}
