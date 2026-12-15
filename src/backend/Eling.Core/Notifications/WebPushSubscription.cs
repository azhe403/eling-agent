namespace Eling.Core.Notifications;

/// <summary>
/// One browser push subscription: the push service endpoint plus the keys the
/// sender encrypts the payload with. Stored machine-wide so every dashboard
/// origin that subscribed (dev port, packaged port, another host name) is
/// remembered, and keyed by <paramref name="Endpoint"/> - the browser returns
/// the same endpoint for the same service-worker registration.
/// </summary>
/// <param name="Endpoint">Absolute push service URL (https).</param>
/// <param name="P256dh">Base64url-encoded P-256 user-agent public key.</param>
/// <param name="Auth">Base64url-encoded 16-byte authentication secret.</param>
/// <param name="Label">Optional human hint (browser user agent), never rendered as a secret.</param>
/// <param name="CreatedAt">UTC time the subscription was first stored.</param>
public sealed record WebPushSubscription(
    string Endpoint,
    string P256dh,
    string Auth,
    string? Label,
    DateTimeOffset CreatedAt);
