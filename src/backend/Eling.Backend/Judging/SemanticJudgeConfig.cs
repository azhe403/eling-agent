namespace Eling.Backend.Judging;

/// <summary>
/// Per-user semantic judge settings, persisted at <c>&lt;user-scope&gt;/config/semantic-judge.json</c>.
/// </summary>
/// <remarks>
/// The judge calls a saved AI provider, which holds the endpoint and key. BaseUrl and ApiKey
/// are only read to migrate older files, and are dropped once that succeeds.
/// </remarks>
public sealed record SemanticJudgeConfig
{
    /// <summary>Whether the judge participates in memory saves. Defaults to off.</summary>
    public bool Enabled { get; init; }

    /// <summary>The saved AI provider the judge calls, as its id string.</summary>
    public string? ProviderId { get; init; }

    /// <summary>The model of that provider the judge asks.</summary>
    public string? Model { get; init; }

    /// <summary>Seconds for one judge call; null uses the default of the provider kind.</summary>
    public int? TimeoutSeconds { get; init; }

    /// <summary>Endpoint of an older file. Migrated into an API provider, then dropped.</summary>
    public string? BaseUrl { get; init; }

    /// <summary>Key of an older file. Migrated into an API provider, then dropped. Never returned.</summary>
    public string? ApiKey { get; init; }
}
