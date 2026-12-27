namespace Eling.Desktop.Models;

/// <summary>One choice of a filter list: what is sent and what is shown.</summary>
public sealed record FilterOperator(
    string Value,
    string Label)
{
    public override string ToString() => Label;
}
