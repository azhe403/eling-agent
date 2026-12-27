namespace Eling.Desktop.Models;

/// <summary>One line of a list on the home page: a colored dot, a title, a detail and a value on the right.</summary>
public sealed record HomeRow(
    string Color,
    string Title,
    string Detail,
    string Meta)
{
    public bool HasDetail => Detail.Length > 0;
}
