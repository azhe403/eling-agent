namespace Eling.Core.Database.SqlCompletion;

/// <summary>
/// One completion suggestion. <paramref name="Kind"/> is the Monaco kind name
/// ("Keyword", "Field", "Class") so the client can map it directly.
/// </summary>
public sealed record SqlCompletionItem(
    string Label,
    string Kind,
    string InsertText,
    string? Detail = null,
    string? SortText = null);
