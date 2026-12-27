using System.Linq;
using System.Globalization;
using System.Collections.Generic;
namespace Eling.Desktop.Models;

/// <summary>
/// One rendered audit row: the wire entry flattened to the columns the page
/// shows, so the view template stays a plain binding and the fallbacks
/// (scope, target) are decided here, where a test can see them.
/// </summary>
public sealed record AuditRow(
    string TimestampText,
    string Trail,
    string TrailBrush,
    string Actor,
    string Category,
    string Action,
    string ScopeText,
    string TargetText)
{
    /// <summary>The entry the row shows, for its details.</summary>
    public AuditEventDto? Entry { get; init; }

    /// <summary>The values of the details, without the empty ones.</summary>
    public IReadOnlyList<AuditField> Fields => Entry is null ? [] : new[]
    {
        new AuditField("Time", TimestampText), new AuditField("Trail", Trail), new AuditField("Category", Category),
        new AuditField("Action", Action), new AuditField("Actor", Entry.Actor), new AuditField("Source", Entry.Source),
        new AuditField("Outcome", Entry.Outcome), new AuditField("Scope", Entry.Scope ?? ""), new AuditField("Project", Entry.ProjectRoot ?? ""),
        new AuditField("Target", Entry.Target ?? ""), new AuditField("Path", Entry.Path ?? ""), new AuditField("Query", Entry.Query ?? ""),
        new AuditField("Results", Number(Entry.ResultCount)), new AuditField("Matches", Number(Entry.Matches)),
        new AuditField("Bytes", Number(Entry.ByteSize)), new AuditField("Duration (ms)", Number(Entry.DurationMs)),
        new AuditField("Before", Describe(Entry.PreviousMetadata)), new AuditField("After", Describe(Entry.Metadata))
    }.Where(entry => !string.IsNullOrEmpty(entry.Value)).ToList();

    private static string Number(long? value) => value?.ToString(CultureInfo.InvariantCulture) ?? "";

    private static string Describe(AuditMetadataDto? state)
    {
        if (state is null) return "";
        var lines = new List<string>();
        if (state.Status is { Length: > 0 }) lines.Add($"Status: {state.Status}");
        if (state.Tags is { Count: > 0 }) lines.Add($"Tags: {string.Join(", ", state.Tags)}");
        if (state.MemorySource is { Length: > 0 }) lines.Add($"Source: {state.MemorySource}");
        if (state.Content is { Length: > 0 }) lines.Add(state.Content);
        return string.Join('\n', lines);
    }

    public static AuditRow From(AuditEventDto entry) => new(
        entry.Timestamp.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss"),
        entry.Trail,
        entry.Trail == "change" ? "#f59e0b" : "#38bdf8",
        string.IsNullOrEmpty(entry.Actor) ? "\u2014" : entry.Actor,
        entry.Category,
        entry.Action,
        entry.Scope ?? "\u2014",
        entry.Target ?? entry.Path ?? "\u2014") { Entry = entry };

    /// <summary>
    /// Identity across pages: two trails paged separately can hand back the
    /// same entry at a window boundary, and the merged list must show it once.
    /// </summary>
    public static string DedupKey(AuditEventDto entry) =>
        $"{entry.Timestamp:O}|{entry.Trail}|{entry.Action}|{entry.Actor}|{entry.Target}|{entry.Path}|{entry.Scope}";
}
