namespace Eling.Core.Notifications;

/// <summary>
/// Display titles for the shared topic stream. The topic names are a wire
/// contract several surfaces consume, so this map - not the producers - is the
/// one place that decides how a topic reads to a person. A new topic needs one
/// line here; an unknown topic still gets a readable fallback.
/// </summary>
public static class NotificationTopicTitles
{
    private static readonly Dictionary<string, string> Titles = new(StringComparer.Ordinal)
    {
        ["dashboard"] = "Memory changed",
        ["coordinator"] = "Memory changed",
        ["codebase"] = "Codebase index changed",
        ["runtimes"] = "Runtime list changed",
        ["databases"] = "Database registry changed",
        ["skills"] = "Skill catalog changed",
        ["docs"] = "Docs changed",
        ["audit:changes"] = "Audit trail changed",
        ["audit:access"] = "Audit access trail changed",
        ["commit-lease"] = "Commit lease changed",
    };

    public static string TitleFor(string topic)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(topic);
        return Titles.TryGetValue(topic, out var title) ? title : $"Activity: {topic}";
    }
}
