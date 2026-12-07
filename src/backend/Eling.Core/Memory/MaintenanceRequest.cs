namespace Eling.Core.Memory;

public sealed class MaintenanceRequest
{
    public MaintenanceScope Scope { get; set; } = MaintenanceScope.Merged;
    public bool DryRun { get; set; } = true;
    // Reconcile is not in the defaults: without a store resolver it can only
    // report "skipped", so it stays opt-in until the resolver lands.
    public HashSet<MaintenanceOperation> Operations { get; set; } = new()
    {
        MaintenanceOperation.Dedup,
        MaintenanceOperation.Merge,
        MaintenanceOperation.Cleanup
    };
    public HashSet<string> ApproveFindingIds { get; set; } = new();

    /// <summary>
    /// Memory ids the caller explicitly wants archived. Naming an id IS the
    /// approval, so the archive operation applies without a second
    /// <see cref="ApproveFindingIds"/> round trip; an id that exists in no
    /// scanned scope is counted as skipped.
    /// </summary>
    public HashSet<string> ArchiveMemoryIds { get; set; } = new();

    /// <summary>
    /// Memory ids the caller wants to export as a skill. The memory content
    /// becomes the skill body; the memory is archived afterward so it leaves
    /// recall. Naming an id IS the approval.
    /// </summary>
    public HashSet<string> ExportSkillMemoryIds { get; set; } = new();

    /// <summary>
    /// Skill name for the exported skill. When omitted, a name is derived
    /// from the memory content (first 50 chars, kebab-cased).
    /// </summary>
    public string? ExportSkillName { get; set; }

    /// <summary>
    /// One-line description for the exported skill. When omitted, derived
    /// from the memory content.
    /// </summary>
    public string? ExportSkillDescription { get; set; }

    /// <summary>
    /// Overlapping memories the agent has reviewed and wants merged into one.
    /// The oldest id survives (stable identity) and receives
    /// <see cref="ConsolidateContent"/>; the rest become Superseded. Naming the
    /// ids together with the content IS the approval.
    /// </summary>
    public HashSet<string> ConsolidateMemoryIds { get; set; } = new();

    /// <summary>
    /// The agent-authored merged text. Required: the server never invents
    /// merged prose, so a missing or blank value produces no finding.
    /// </summary>
    public string? ConsolidateContent { get; set; }
    public double SimilarityThreshold { get; set; } = 0.8;
    public int StaleDays { get; set; } = 90;
}
