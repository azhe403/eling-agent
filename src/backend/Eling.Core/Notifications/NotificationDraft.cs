namespace Eling.Core.Notifications;

/// <summary>
/// What a producer supplies; the store owns <see cref="ElingNotification.Id"/>,
/// the clock and the cap. <c>ReadAt</c> is set by the store's callers only for
/// activity entries, which are born read so they never inflate the badge.
/// </summary>
public sealed record NotificationDraft(
    string Kind,
    string Level,
    string Title,
    string Message,
    string Source,
    string? Workspace = null,
    string? Link = null,
    string? TargetId = null,
    string? DedupeKey = null,
    DateTimeOffset? CreatedAt = null,
    DateTimeOffset? ReadAt = null);
