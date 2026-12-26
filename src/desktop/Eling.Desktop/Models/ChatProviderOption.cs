namespace Eling.Desktop.Models;

/// <summary>One entry of the chat's provider picker. A chat that cannot use it shows why.</summary>
public sealed record ChatProviderOption(
    string Id,
    string Name,
    string Description,
    bool IsAvailable,
    bool IsSelected)
{
    public string Mark => IsSelected ? "✓" : "";
}
