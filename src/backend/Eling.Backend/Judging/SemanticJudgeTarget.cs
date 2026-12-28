using Eling.Backend.Agent.Services;

namespace Eling.Backend.Judging;

/// <summary>The saved provider and model the judge calls, with the timeout of one call.</summary>
public sealed record SemanticJudgeTarget
{
    public required ProviderProfile Profile { get; init; }

    public required string Model { get; init; }

    /// <summary>Null means the default of the provider kind.</summary>
    public required int? TimeoutSeconds { get; init; }
}
