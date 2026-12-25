using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;

namespace DevRelay;

/// <summary>
/// What the relay must remember about its MCP client to swap the backend behind it.
/// </summary>
/// <remarks>
/// Two protocol generations reach the relay. Older clients open with
/// <c>initialize</c>, which a replacement backend has to see again. Since
/// revision 2026-07-28 there is no handshake: the client probes with
/// <c>server/discover</c>, every request carries its own metadata, and the only
/// state held by a backend is the open <c>subscriptions/listen</c> requests.
/// Free of processes and streams so it can be tested on its own.
/// </remarks>
internal sealed class McpClientSession
{
    private const string SubscriptionIdKey = "io.modelcontextprotocol/subscriptionId";

    private readonly object _gate = new();
    private readonly Dictionary<string, McpSubscription> _subscriptions = new();
    private readonly TaskCompletionSource _connected = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private string? _initializeId;
    private int _generation;

    /// <summary>Completes once the client got its first reply, whatever it asked.</summary>
    public Task Connected => _connected.Task;

    /// <summary>The client's <c>initialize</c> line; null for a client that sends none.</summary>
    public string? InitializeLine { get; private set; }

    /// <summary>
    /// Whether the client got its <c>initialize</c> reply. Until then a replacement
    /// backend's reply must be forwarded, not swallowed as a replay.
    /// </summary>
    public bool InitializeAnswered { get; private set; }

    /// <summary>Records a line the client sent.</summary>
    public void OnClientLine(string line)
    {
        using var message = Parse(line);
        if (message is null || Text(message.RootElement, "method") is not { } method) return;
        var root = message.RootElement;

        lock (_gate)
        {
            switch (method)
            {
                case "initialize" when InitializeLine is null:
                    InitializeLine = line;
                    _initializeId = Raw(root, "id");
                    break;
                case "subscriptions/listen" when Raw(root, "id") is { } id:
                    _subscriptions[id] = new McpSubscription
                    {
                        RequestLine = line,
                        WantsToolsListChanged = Member(Member(Member(root, "params"), "notifications"), "toolsListChanged")
                            is { ValueKind: JsonValueKind.True }
                    };
                    break;
                case "notifications/cancelled" when Raw(Member(root, "params"), "requestId") is { } cancelled:
                    _subscriptions.Remove(cancelled);
                    break;
            }
        }
    }

    /// <summary>
    /// Records a line the backend sent and returns what the client should get for
    /// it: normally the line itself. The acknowledgement of a reopened subscription
    /// is not repeated; a client that asked for it is told that the tools may have
    /// changed instead. <paramref name="generation"/> names the backend that wrote the
    /// line, because output of a replaced one can still be read after the swap.
    /// </summary>
    public string? OnBackendLine(string line, int generation)
    {
        using var message = Parse(line);
        if (message is null) return line;
        var root = message.RootElement;

        lock (_gate)
        {
            if (Text(root, "method") is { } method)
            {
                if (method != "notifications/subscriptions/acknowledged") return line;

                var id = Raw(Member(Member(root, "params"), "_meta"), SubscriptionIdKey);
                if (id is null || !_subscriptions.TryGetValue(id, out var subscription)) return line;

                var first = !subscription.Acknowledged;
                subscription.Acknowledged = true;
                var reopened = subscription.Reopening && generation == _generation;
                if (reopened) subscription.Reopening = false;
                if (first) return line;
                return reopened && subscription.WantsToolsListChanged ? ToolsListChanged(id) : null;
            }

            if (Raw(root, "id") is not { } answered) return line;

            _subscriptions.Remove(answered);
            if (answered == _initializeId) InitializeAnswered = true;
            _connected.TrySetResult();
            return line;
        }
    }

    /// <summary>Marks the start of another backend and returns its generation.</summary>
    public int BeginBackend()
    {
        lock (_gate) return ++_generation;
    }

    /// <summary>The subscription requests a replacement backend has to receive again.</summary>
    public IReadOnlyList<string> ReopenSubscriptions()
    {
        lock (_gate)
        {
            foreach (var subscription in _subscriptions.Values) subscription.Reopening = true;
            return _subscriptions.Values.Select(subscription => subscription.RequestLine).ToList();
        }
    }

    // The client matches the notification to its stream by the subscription id.
    private static string ToolsListChanged(string rawId) =>
        """{"jsonrpc":"2.0","method":"notifications/tools/list_changed","params":{"_meta":{"""
        + $"\"{SubscriptionIdKey}\":{rawId}" + "}}}";

    private static JsonDocument? Parse(string line)
    {
        try { return JsonDocument.Parse(line); }
        catch (JsonException) { return null; }
    }

    private static JsonElement? Member(JsonElement? parent, string name) =>
        parent is { ValueKind: JsonValueKind.Object } value && value.TryGetProperty(name, out var member) ? member : null;

    private static string? Text(JsonElement parent, string name) =>
        Member(parent, name) is { ValueKind: JsonValueKind.String } value ? value.GetString() : null;

    // Ids are strings or numbers; the raw JSON keeps 1 and "1" apart.
    private static string? Raw(JsonElement? parent, string name) =>
        Member(parent, name) is { ValueKind: JsonValueKind.String or JsonValueKind.Number } value ? value.GetRawText() : null;
}
