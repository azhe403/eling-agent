namespace Eling.Core.Notifications;

/// <summary>
/// One entry in the machine-shared notification feed: a durable record of
/// something that happened (activity) or something that needs a person
/// (attention). Persisted in <c>notifications.json</c> and pushed to every
/// subscriber as a full snapshot, so a client never has to merge deltas.
/// </summary>
/// <param name="Id">ULID, the repo id convention.</param>
/// <param name="Kind">Lowercase snake_case identity, e.g. <c>approval_pending</c> or <c>activity_skills</c>.</param>
/// <param name="Level">One of <see cref="NotificationLevel"/>.</param>
/// <param name="Title">Short human line shown in the list.</param>
/// <param name="Message">The detail under the title.</param>
/// <param name="Source">Who raised it: a subsystem name or <c>topic:&lt;name&gt;</c>.</param>
/// <param name="Workspace">Workspace root when the event belongs to one.</param>
/// <param name="Link">Dashboard route to open when the entry is clicked.</param>
/// <param name="TargetId">Id of the thing the entry is about, so a producer can resolve it later.</param>
/// <param name="DedupeKey">Store-internal upsert key; persisted but never rendered.</param>
/// <param name="CreatedAt">UTC creation time (refreshed by an upsert).</param>
/// <param name="ReadAt">UTC read time; null means unread.</param>
public sealed record ElingNotification(
    string Id,
    string Kind,
    string Level,
    string Title,
    string Message,
    string Source,
    string? Workspace,
    string? Link,
    string? TargetId,
    string? DedupeKey,
    DateTimeOffset CreatedAt,
    DateTimeOffset? ReadAt);
