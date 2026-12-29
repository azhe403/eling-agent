namespace Eling.Desktop.Models;

/// <summary>A piece of an index label: plain text, or the part the search matched.</summary>
public sealed record EsNamePart(
    string Text,
    bool IsMatch);
