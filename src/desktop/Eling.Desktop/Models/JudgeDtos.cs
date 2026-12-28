namespace Eling.Desktop.Models;

/// <summary>
/// The judge settings view as GET/PUT /api/judge/config reports it. It names the saved AI provider
/// the judge uses; no key is part of it.
/// </summary>
public sealed record JudgeConfigDto
{
    public bool Enabled { get; init; }

    public string? ProviderId { get; init; }

    public string? ProviderName { get; init; }

    public string? ProviderKind { get; init; }

    public string? Model { get; init; }

    public int TimeoutSeconds { get; init; }

    public bool IsConfigured { get; init; }

    /// <summary>Why the judge cannot run yet, or null when it can.</summary>
    public string? Problem { get; init; }
}

/// <summary>The outcome of one judge call made to test a provider.</summary>
public sealed record JudgeTestResultDto(
    bool Ok,
    string Message);
