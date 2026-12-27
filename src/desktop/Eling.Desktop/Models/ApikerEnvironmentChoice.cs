namespace Eling.Desktop.Models;

/// <summary>An environment a run can use: the module's own or an ancestor's.</summary>
public sealed record ApikerEnvironmentChoice(
    string Name,
    string BaseUrl,
    string Label)
{
    public override string ToString() => Label;
}
