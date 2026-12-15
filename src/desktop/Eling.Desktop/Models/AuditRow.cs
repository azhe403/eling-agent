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
    public static AuditRow From(AuditEventDto entry) => new(
        entry.Timestamp.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss"),
        entry.Trail,
        entry.Trail == "change" ? "#f59e0b" : "#38bdf8",
        string.IsNullOrEmpty(entry.Actor) ? "\u2014" : entry.Actor,
        entry.Category,
        entry.Action,
        entry.Scope ?? "\u2014",
        entry.Target ?? entry.Path ?? "\u2014");

    /// <summary>
    /// Identity across pages: two trails paged separately can hand back the
    /// same entry at a window boundary, and the merged list must show it once.
    /// </summary>
    public static string DedupKey(AuditEventDto entry) =>
        $"{entry.Timestamp:O}|{entry.Trail}|{entry.Action}|{entry.Actor}|{entry.Target}|{entry.Path}|{entry.Scope}";
}
