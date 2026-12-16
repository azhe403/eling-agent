using System.Net;
using System.Text.Json;
using Eling.Core.Notifications;
using Microsoft.Extensions.Logging;
using WebPush;

namespace Eling.Core.Notifications;

/// <summary>
/// Sends one payload to every stored browser subscription through the WebPush
/// library (RFC 8291 payload encryption + the VAPID JWT). Best-effort: one
/// unreachable browser never fails the fan-out. A push service answering
/// 404/410 removes that subscription - it can never come back - while any
/// other error keeps it for the next attempt.
/// </summary>
public sealed class WebPushSender : IWebPushSender
{
    private static readonly JsonSerializerOptions PayloadJson = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    private readonly IWebPushSubscriptionStore _webSubscriptionStore;
    private readonly ILogger<WebPushSender> _logger;
    private readonly WebPushClient _webClient;
    private readonly VapidDetails _vapid;

    public WebPushSender(
        IWebPushSubscriptionStore subscriptions,
        WebPushOptions options,
        ILogger<WebPushSender> logger,
        HttpClient? httpClient = null)
    {
        ArgumentNullException.ThrowIfNull(subscriptions);
        ArgumentNullException.ThrowIfNull(options);
        _webSubscriptionStore = subscriptions;
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        // The optional client is the test seam: the real path uses the library's
        // own default HttpClient.
        _webClient = httpClient is null ? new WebPushClient() : new WebPushClient(httpClient);
        _vapid = new VapidDetails(options.Subject, options.PublicKey, options.PrivateKey);
    }

    public async Task<WebPushSendResult> SendAsync(WebPushPayload payload, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(payload);

        var subscriptions = await _webSubscriptionStore.ListAsync(ct).ConfigureAwait(false);
        if (subscriptions.Count == 0) return new WebPushSendResult(0, 0, 0);

        var json = JsonSerializer.Serialize(payload, PayloadJson);
        var sent = 0;
        var failed = 0;
        var gone = new List<string>();

        foreach (var subscription in subscriptions)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                await _webClient.SendNotificationAsync(
                    new PushSubscription(subscription.Endpoint, subscription.P256dh, subscription.Auth),
                    json,
                    _vapid,
                    ct).ConfigureAwait(false);
                sent++;
            }
            catch (WebPushException ex) when (ex.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone)
            {
                gone.Add(subscription.Endpoint);
                _logger.LogInformation(
                    "Browser push subscription at {Host} is gone ({StatusCode}); removing it.",
                    HostOf(subscription.Endpoint),
                    ex.StatusCode);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                failed++;
                _logger.LogWarning(
                    ex,
                    "Browser push to {Host} failed; keeping the subscription for a retry.",
                    HostOf(subscription.Endpoint));
            }
        }

        if (gone.Count > 0)
        {
            await _webSubscriptionStore.RemoveManyAsync(gone, ct).ConfigureAwait(false);
        }

        return new WebPushSendResult(sent, failed, gone.Count);
    }

    /// <summary>The endpoint path carries a capability token, so logs only name the service.</summary>
    private static string HostOf(string endpoint) =>
        Uri.TryCreate(endpoint, UriKind.Absolute, out var uri) ? uri.Host : "unknown";
}
