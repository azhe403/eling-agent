using Eling.Desktop.Formatting;

namespace Eling.Desktop.Models;

/// <summary>A model in the chat's drop-down. An empty name leaves the choice to the provider.</summary>
public sealed record ChatModelOption(
    string Name,
    bool IsSelected,
    long? ContextSize = null,
    bool IsSizeEstimated = false,
    string Label = "")
{
    public const string DefaultText = "Default model";

    public string Text => Name.Length == 0 ? DefaultText : Name;

    /// <summary>The name with the version it stands for, such as "opus · Opus 5.6".</summary>
    public static string Describe(string name, string label)
    {
        var text = name.Length == 0 ? DefaultText : name;
        return label.Length == 0 ? text : $"{text} · {label}";
    }

    /// <summary>The size of the model's context, or empty while it is not known. "~" marks an estimate.</summary>
    public string ContextText => ContextSize is { } size ? (IsSizeEstimated ? "~" : "") + TokenText.Format(size) : "";

    public string Mark => IsSelected ? "✓" : "";

    /// <summary>The list searches in this text while the user types.</summary>
    public override string ToString() => Text;
}
