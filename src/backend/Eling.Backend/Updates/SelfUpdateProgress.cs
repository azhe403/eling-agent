namespace Eling.Backend.Updates;

/// <summary>One progress tick of a running install.</summary>
public sealed record SelfUpdateProgress
{
    public string Phase { get; init; } = SelfUpdatePhase.Idle;

    public int Percent { get; init; }

    public string? Message { get; init; }
}
