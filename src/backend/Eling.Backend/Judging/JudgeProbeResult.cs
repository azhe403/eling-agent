namespace Eling.Backend.Judging;

/// <summary>The outcome of one judge call made to test a provider.</summary>
public sealed record JudgeProbeResult(
    bool Ok,
    string Message);
