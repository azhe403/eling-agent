namespace Eling.Desktop.Models;

/// <summary>Health of a job's own endpoint or log, never a change of its status.</summary>
public sealed record JobHealth(
    string Kind,
    string Label,
    string Summary)
{
    public bool IsBad => Kind != "ok";

    public static readonly JobHealth Unreachable =
        new("unreachable", "health: unreachable", "The endpoint did not answer on /hc, /health or /healthz.");
}
