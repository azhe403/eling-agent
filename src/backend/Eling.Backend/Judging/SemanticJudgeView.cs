namespace Eling.Backend.Judging;

/// <summary>
/// What the judge settings page shows. It names the provider and never carries a key.
/// </summary>
public sealed record SemanticJudgeView
{
    public bool Enabled { get; init; }

    public string? ProviderId { get; init; }

    public string? ProviderName { get; init; }

    /// <summary>The kind of the provider: <c>api</c> or <c>claude-code</c>.</summary>
    public string? ProviderKind { get; init; }

    public string? Model { get; init; }

    /// <summary>The timeout in use: the stored one, or the default of the provider kind.</summary>
    public int TimeoutSeconds { get; init; }

    /// <summary>True when the judge is enabled and has a usable provider and model.</summary>
    public bool IsConfigured { get; init; }

    /// <summary>Why the provider cannot be used, or null when it can.</summary>
    public string? Problem { get; init; }
}
