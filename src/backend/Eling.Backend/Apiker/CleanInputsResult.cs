namespace Eling.Backend.Apiker;

/// <summary>The cleaned JSON object, or the reason it was rejected.</summary>
public sealed record CleanInputsResult(
    string? Json,
    string? Error);
