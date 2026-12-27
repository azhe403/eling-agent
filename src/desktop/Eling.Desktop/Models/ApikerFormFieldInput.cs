namespace Eling.Desktop.Models;

/// <summary>One form field as presets keep it and a run sends it.</summary>
public sealed record ApikerFormFieldInput(
    string Name,
    string Value,
    bool Enabled = true,
    bool IsFile = false);
