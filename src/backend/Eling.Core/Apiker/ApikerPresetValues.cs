namespace Eling.Core.Apiker;

/// <summary>The per-call values a preset contributes to a run.</summary>
public sealed record ApikerPresetValues(
    IReadOnlyDictionary<string, string> Query,
    IReadOnlyDictionary<string, string> Variables,
    string? Body,
    ApikerBodyType? BodyType = null,
    IReadOnlyList<ApikerFormField>? FormFields = null);
