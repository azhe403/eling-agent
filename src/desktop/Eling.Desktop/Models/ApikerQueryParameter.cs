namespace Eling.Desktop.Models;

/// <summary>A query parameter of a stored path: the name sent and the placeholder it fills.</summary>
public sealed record ApikerQueryParameter(
    string Label,
    string Key);
