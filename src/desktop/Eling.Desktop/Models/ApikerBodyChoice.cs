namespace Eling.Desktop.Models;

/// <summary>One entry of the body type box; a null value follows the stored step.</summary>
public sealed record ApikerBodyChoice(
    string? Value,
    string Label)
{
    public override string ToString() => Label;
}
