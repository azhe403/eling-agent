namespace Eling.Desktop.Models;

/// <summary>A column header of the data grid.</summary>
public sealed record GridColumn(
    string Name,
    string Mark,
    double Width);
