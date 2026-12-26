namespace Eling.Desktop.Models;

/// <summary>A model in the chat's drop-down. An empty name leaves the choice to the provider.</summary>
public sealed record ChatModelOption(
    string Name,
    bool IsSelected)
{
    public const string DefaultText = "Default model";

    public string Text => Name.Length == 0 ? DefaultText : Name;

    public string Mark => IsSelected ? "✓" : "";

    /// <summary>The list searches in this text while the user types.</summary>
    public override string ToString() => Text;
}
