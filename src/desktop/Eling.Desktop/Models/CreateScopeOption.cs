namespace Eling.Desktop.Models;

/// <summary>
/// One entry in the create-memory scope picker: the label the user sees and
/// the API scope it targets (a workspace root, <c>all</c>, or <c>global</c>).
/// </summary>
public sealed record CreateScopeOption(
    string Label,
    string ApiScope);
