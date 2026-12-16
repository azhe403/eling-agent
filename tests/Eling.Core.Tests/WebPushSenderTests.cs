using System.Buffers.Text;
using System.Net;
using System.Security.Cryptography;
using Eling.Core.Notifications;
using Microsoft.Extensions.Logging.Abstractions;
using WebPush;
using Xunit;

namespace Eling.Core.Tests;

/// <summary>
/// The fan-out contract: a dead subscription is pruned, a transient failure is
/// kept, and a delivered one is counted. The HTTP layer is stubbed while the
/// library's real encryption runs, so the subscription keys must be real.
/// </summary>
public sealed class WebPushSenderTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(), "eling-web-push-sender-" + Guid.NewGuid().ToString("N"));

    private string StorePath => Path.Combine(_root, "web-push-subscriptions.json");

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    private JsonWebPushSubscriptionStore NewStore() => new(StorePath);

    /// <summary>A real uncompressed P-256 point: the library encrypts against it.</summary>
    private static string NewP256dh()
    {
        using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var parameters = ecdsa.ExportParameters(false);
        var point = new byte[65];
        point[0] = 0x04;
        parameters.Q.X!.CopyTo(point, 1);
        parameters.Q.Y!.CopyTo(point, 33);
        return Base64Url.EncodeToString(point);
    }

    private static WebPushSubscription Sub(string endpoint) => new(
        endpoint,
        NewP256dh(),
        Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(16)),
        "test-browser",
        DateTimeOffset.UtcNow);

    private static WebPushOptions Options()
    {
        var vapid = VapidHelper.GenerateVapidKeys();
        return new WebPushOptions("mailto:test@localhost", vapid.PublicKey, vapid.PrivateKey);
    }

    [Fact]
    public async Task Send_PrunesGone_KeepsServerError_CountsSent()
    {
        var store = NewStore();
        await store.UpsertAsync(Sub("https://push.example/gone"));
        await store.UpsertAsync(Sub("https://push.example/error"));
        await store.UpsertAsync(Sub("https://push.example/ok"));

        var sender = new WebPushSender(
            store,
            Options(),
            NullLogger<WebPushSender>.Instance,
            new HttpClient(new StatusHandler(request => request.RequestUri!.AbsolutePath switch
            {
                "/gone" => HttpStatusCode.Gone,
                "/error" => HttpStatusCode.InternalServerError,
                _ => HttpStatusCode.Created,
            })));

        var result = await sender.SendAsync(new WebPushPayload(
            "entry-1", "Approval waiting", "A tool wants to run.", "/dashboard/approvals", "warning", "tool-approval"));

        Assert.Equal(1, result.Sent);
        Assert.Equal(1, result.Failed);
        Assert.Equal(1, result.Removed);
        var remaining = await store.ListAsync();
        Assert.Equal(
            ["https://push.example/error", "https://push.example/ok"],
            remaining.Select(s => s.Endpoint).OrderBy(e => e, StringComparer.Ordinal));
    }

    [Fact]
    public async Task Send_NoSubscriptions_ReturnsZeroWithoutNetwork()
    {
        var requests = 0;
        var sender = new WebPushSender(
            NewStore(),
            Options(),
            NullLogger<WebPushSender>.Instance,
            new HttpClient(new StatusHandler(_ =>
            {
                requests++;
                return HttpStatusCode.Created;
            })));

        var result = await sender.SendAsync(new WebPushPayload(
            "entry-1", "Title", "Body", null, "info", "test"));

        Assert.Equal(new WebPushSendResult(0, 0, 0), result);
        Assert.Equal(0, requests);
    }

    private sealed class StatusHandler(Func<HttpRequestMessage, HttpStatusCode> status) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(status(request)));
    }
}
