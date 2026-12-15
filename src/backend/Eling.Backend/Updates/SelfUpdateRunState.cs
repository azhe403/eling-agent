namespace Eling.Backend.Updates;

/// <summary>
/// Live state of the install action, served to the dashboard while it polls:
/// the current phase and percentage, the last result, and whether a run is
/// still going.
/// </summary>
public sealed record SelfUpdateRunState
{
    public string Phase { get; init; } = SelfUpdatePhase.Idle;

    public int Percent { get; init; }

    public string? Message { get; init; }

    public bool Running { get; init; }

    public SelfUpdateResult? Result { get; init; }

    public DateTimeOffset UpdatedAt { get; init; }
}
