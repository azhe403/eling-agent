namespace Eling.Desktop.Models;

/// <summary>
/// The judge settings view as GET/PUT /api/judge/config reports it. The API key
/// itself is never part of the view - only whether one is stored.
/// </summary>
public sealed record JudgeConfigDto(
    bool Enabled,
    string? BaseUrl,
    string? Model,
    bool HasApiKey,
    bool IsConfigured,
    int? TimeoutSeconds);

/// <summary>The models the judge provider endpoint offers.</summary>
public sealed record JudgeModelListDto(List<string> Models);

/// <summary>The outcome of one judge provider probe.</summary>
public sealed record JudgeTestResultDto(
    bool Ok,
    string Message);
