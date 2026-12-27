namespace Eling.Desktop.Models;

/// <summary>A choice in the workspace filter; no root means every workspace.</summary>
public sealed record LeaseWorkspaceOption(
    string? Root,
    string Name)
{
    public override string ToString() => Name;
}
