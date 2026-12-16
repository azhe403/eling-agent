using Eling.Core.Notifications;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Eling.Backend.Notifications;

/// <summary>
/// The browser push surface: the public VAPID config, per-browser subscription
/// management and a test send. Mapped only by the dashboard owner, which is
/// also the process that runs the dispatcher. The VAPID private key is never
/// part of any response.
/// </summary>
public static class WebPushEndpoints
{
    /// <summary>How many browser subscriptions one machine keeps.</summary>
    public const int MaxSubscriptions = 500;

    private const int MaxEndpointLength = 2048;
    private const int MaxKeyLength = 256;
    private const int MaxLabelLength = 256;

    /// <summary>Body for subscribing one browser.</summary>
    public sealed record SubscribeRequest(
        string? Endpoint,
        SubscribeKeys? Keys,
        string? Label);

    /// <summary>The subscription's encryption keys, exactly as the browser returned them.</summary>
    public sealed record SubscribeKeys(
        string? P256dh,
        string? Auth);

    /// <summary>Body for removing one browser.</summary>
    public sealed record UnsubscribeRequest(string? Endpoint);

    public static WebApplication MapWebPushEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/api/notifications/push");

        group.MapGet("/config", (IServiceProvider services) =>
        {
            var options = services.GetService<WebPushOptions>();
            return Results.Ok(new
            {
                enabled = options is not null,
                publicKey = options?.PublicKey,
                subject = options?.Subject,
            });
        });

        group.MapPost("/subscribe", async (
            SubscribeRequest? body,
            IWebPushSubscriptionStore store,
            IServiceProvider services,
            CancellationToken ct) =>
        {
            if (services.GetService<WebPushOptions>() is null)
            {
                return Results.BadRequest("Browser push is not configured on this machine.");
            }

            var endpoint = body?.Endpoint?.Trim();
            if (!IsValidEndpoint(endpoint))
            {
                return Results.BadRequest("endpoint must be an absolute http(s) URL.");
            }

            var p256dh = body?.Keys?.P256dh?.Trim();
            var auth = body?.Keys?.Auth?.Trim();
            if (string.IsNullOrWhiteSpace(p256dh) || p256dh.Length > MaxKeyLength ||
                string.IsNullOrWhiteSpace(auth) || auth.Length > MaxKeyLength)
            {
                return Results.BadRequest("keys.p256dh and keys.auth are required.");
            }

            var existing = await store.ListAsync(ct);
            if (existing.Count >= MaxSubscriptions &&
                !existing.Any(s => string.Equals(s.Endpoint, endpoint, StringComparison.Ordinal)))
            {
                return Results.BadRequest($"At most {MaxSubscriptions} browser subscriptions are kept.");
            }

            var label = body?.Label?.Trim();
            if (label is { Length: > MaxLabelLength })
            {
                label = label[..MaxLabelLength];
            }

            await store.UpsertAsync(
                new WebPushSubscription(endpoint!, p256dh, auth, label, DateTimeOffset.UtcNow),
                ct);
            return Results.NoContent();
        });

        group.MapPost("/unsubscribe", async (
            UnsubscribeRequest? body,
            IWebPushSubscriptionStore store,
            CancellationToken ct) =>
        {
            var endpoint = body?.Endpoint?.Trim();
            if (string.IsNullOrWhiteSpace(endpoint))
            {
                return Results.BadRequest("endpoint is required.");
            }

            // Idempotent: a browser that already dropped its subscription is not an error.
            await store.RemoveAsync(endpoint, ct);
            return Results.NoContent();
        });

        group.MapPost("/test", async (IServiceProvider services, CancellationToken ct) =>
        {
            var sender = services.GetService<IWebPushSender>();
            if (sender is null)
            {
                return Results.BadRequest("Browser push is not configured on this machine.");
            }

            var result = await sender.SendAsync(
                new WebPushPayload(
                    "web-push-test",
                    "Eling test notification",
                    "If you can read this, browser push works on this device.",
                    "/dashboard",
                    NotificationLevel.Info,
                    "web-push-test"),
                ct);
            return Results.Ok(result);
        });

        return app;
    }

    private static bool IsValidEndpoint(string? endpoint) =>
        !string.IsNullOrWhiteSpace(endpoint) &&
        endpoint.Length <= MaxEndpointLength &&
        Uri.TryCreate(endpoint, UriKind.Absolute, out var uri) &&
        (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);
}
