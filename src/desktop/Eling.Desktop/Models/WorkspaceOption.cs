namespace Eling.Desktop.Models;

/// <summary>One choice of a <see cref="Controls.WorkspaceSelect"/>; no root means every workspace.</summary>
public sealed record WorkspaceOption(
    string? Root,
    string Name)
{
    /// <summary>The path below the name, which tells apart two workspaces with the same name.</summary>
    public string Path => Root ?? "";
    public bool HasPath => Root is not null;
}
