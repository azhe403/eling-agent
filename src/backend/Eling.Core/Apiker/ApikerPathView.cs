namespace Eling.Core.Apiker;

/// <summary>A stored path shaped for the dashboard: the path, and its query as rows.</summary>
public sealed record ApikerPathView
{
    public string PathOrUrl { get; init; } = "";
    /// <summary>Under "keep" the full text; under "fields" the text without the query.</summary>
    public string Path { get; init; } = "";
    public IReadOnlyList<ApikerPathParam> Params { get; init; } = [];
}
