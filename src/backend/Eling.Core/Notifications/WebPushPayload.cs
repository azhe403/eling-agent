namespace Eling.Core.Notifications;

/// <summary>
/// What a browser push carries: enough for the service worker to render the
/// notification and open the owning dashboard route. Kept small on purpose -
/// the push payload is a hint, the feed remains the source of truth.
/// </summary>
/// <param name="Id">The feed entry id; the service worker reuses it as the notification tag.</param>
/// <param name="Title">Short human line.</param>
/// <param name="Body">The detail under the title.</param>
/// <param name="Link">Dashboard route to open on click.</param>
/// <param name="Level">The feed level (info/success/warning/error).</param>
/// <param name="Source">Who raised it.</param>
public sealed record WebPushPayload(
    string Id,
    string Title,
    string Body,
    string? Link,
    string Level,
    string Source);
