namespace Eling.Core.Notifications;

/// <summary>
/// The browser push fan-out, faked by the dispatcher tests. Implementations are
/// best-effort: they never throw for one unreachable browser.
/// </summary>
public interface IWebPushSender
{
    Task<WebPushSendResult> SendAsync(WebPushPayload payload, CancellationToken ct = default);
}
