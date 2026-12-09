using Eling.Core.Apiker;

namespace Eling.Backend.Apiker;

/// <summary>The values a preset contributes to a run, or a coded reason it could not.</summary>
public sealed record ApikerRunPresetOutcome(
    ApikerPresetValues? Values,
    string? ErrorCode,
    string? Error);
