namespace Eling.Desktop.Models;

/// <summary>One entry of the chat's provider picker.</summary>
public sealed record ChatProviderOption(
    string Id,
    string Name,
    string Description,
    bool IsSelected)
{
    public string Mark => IsSelected ? "✓" : "";
}
