namespace Eling.Backend.Apiker;

/// <summary>Body for creating a hand-written request in a module or one of its folders.</summary>
public sealed record ApikerManualRequest(
    string? Method = null,
    string? PathOrUrl = null,
    string? Name = null,
    string? Folder = null);
