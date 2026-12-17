namespace Eling.Backend.Apiker;

/// <summary>Body for duplicating a preset; a blank name means the default "(copy)" one.</summary>
public sealed record ApikerPresetNameRequest(
    string? Name = null);
