namespace Eling.Desktop.Models;

/// <summary>A parent choice in the General form; a null id is the tree root.</summary>
public sealed class ApikerParentOption
{
    public ApikerParentOption(string? id, string label)
    {
        Id = id;
        Label = label;
    }

    public string? Id { get; }

    public string Label { get; }

    public override string ToString() => Label;
}
