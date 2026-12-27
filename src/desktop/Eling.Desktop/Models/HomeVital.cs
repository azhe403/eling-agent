namespace Eling.Desktop.Models;

/// <summary>One number of the home page, its icon and the page it opens.</summary>
public sealed record HomeVital(
    string Label,
    string Value,
    string Detail,
    string Section,
    string Icon);
