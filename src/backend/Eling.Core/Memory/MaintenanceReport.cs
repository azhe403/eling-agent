using System.Text.Json.Serialization;

namespace Eling.Core.Memory;

public sealed class MaintenanceReport
{
    public required bool DryRun { get; init; }
    public required IReadOnlyList<MaintenanceFinding> Findings { get; init; }
    public required MaintenanceStats Stats { get; init; }

    /// <summary>
    /// Run-level conditions that have no finding to attach to, such as a
    /// capability that was requested but is unavailable. Kept apart from
    /// findings so "zero findings" stays distinguishable from "could not check".
    /// Absent from the wire when empty.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<string>? Notes { get; init; }
}
