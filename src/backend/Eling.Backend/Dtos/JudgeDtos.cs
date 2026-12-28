namespace Eling.Backend.Dtos;

/// <summary>
/// Request payload to update semantic judge settings. Null keeps a value; an empty
/// <c>ProviderId</c> or <c>Model</c> clears it.
/// </summary>
public sealed record UpdateJudgeConfigRequest
{
    public bool? Enabled { get; init; }

    public string? ProviderId { get; init; }

    public string? Model { get; init; }

    public int? TimeoutSeconds { get; init; }
}

/// <summary>The provider and model to test. They are used without being saved; null keeps the stored one.</summary>
public sealed record JudgeTestRequest(
    string? ProviderId,
    string? Model);
