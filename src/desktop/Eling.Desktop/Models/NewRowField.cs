namespace Eling.Desktop.Models;

/// <summary>One input of the new row form.</summary>
public sealed class NewRowField(string column)
{
    public string Column { get; } = column;

    public string Value { get; set; } = "";
}
