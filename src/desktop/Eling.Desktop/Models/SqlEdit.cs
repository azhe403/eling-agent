namespace Eling.Desktop.Models;

/// <summary>The editor text and caret after a suggestion was taken.</summary>
public sealed record SqlEdit(
    string Text,
    int Caret);
