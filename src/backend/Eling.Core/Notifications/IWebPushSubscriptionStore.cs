namespace Eling.Core.Notifications;

/// <summary>
/// The browser-push subscription registry. One implementation is shared by
/// every process on the machine (the JSON file store), so the dashboard owner
/// that sends the pushes and an MCP host that only reads never disagree about
/// which browsers are subscribed.
/// </summary>
public interface IWebPushSubscriptionStore
{
    /// <summary>Every stored subscription, newest first.</summary>
    Task<IReadOnlyList<WebPushSubscription>> ListAsync(CancellationToken ct = default);

    /// <summary>Adds a subscription, or refreshes the keys of the one with the same endpoint.</summary>
    Task UpsertAsync(WebPushSubscription subscription, CancellationToken ct = default);

    /// <summary>Removes one endpoint; false when it was not stored.</summary>
    Task<bool> RemoveAsync(string endpoint, CancellationToken ct = default);

    /// <summary>Removes several endpoints at once (dead push services); returns how many existed.</summary>
    Task<int> RemoveManyAsync(IReadOnlyCollection<string> endpoints, CancellationToken ct = default);
}
